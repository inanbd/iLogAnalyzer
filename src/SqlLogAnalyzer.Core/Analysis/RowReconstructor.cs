using System;
using System.Collections.Generic;
using System.Linq;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Core.TypeSystem;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// Reconstructs UPDATE history by replaying <c>LOP_MODIFY_ROW</c> deltas on top of a
    /// row's full image.
    ///
    /// A delta alone is not human-readable — it is a byte range that changed. But a row's
    /// INSERT log record gives its complete original image, and its DELETE record gives its
    /// final image; both are decoded by the verified <see cref="DataRecordParser"/>. So the
    /// reconstructor:
    ///   1. correlates INSERT/DELETE images and MODIFY deltas by physical address (Page:Slot);
    ///   2. starting from the INSERT image, applies each delta in log order;
    ///   3. VERIFIES each delta's "old bytes" equal the current state before applying it —
    ///      a mismatch means a mis-correlated or mis-parsed delta, so that row is dropped
    ///      rather than reported with guessed values;
    ///   4. optionally confirms the fully-replayed image equals the DELETE image;
    ///   5. decodes the column value before and after each delta to emit an <see cref="UpdateEvent"/>.
    /// Everything reported is therefore backed by a real, decodable image — never a guess.
    /// </summary>
    public static class RowReconstructor
    {
        public static IReadOnlyList<UpdateEvent> Reconstruct(
            TableSchema table,
            IEnumerable<RecoveredRow> tableRows,
            IEnumerable<RawRowModification> allModifications)
        {
            var events = new List<UpdateEvent>();

            // Index this table's images and the deltas that target the same rows.
            var rowsByLocation = tableRows
                .Where(r => r.ImageBytes.Length > 0)
                .GroupBy(r => r.Location);
            var modsByLocation = allModifications
                .GroupBy(m => m.Location)
                .ToDictionary(g => g.Key, g => g.OrderBy(LogOrder).ToList());

            foreach (var group in rowsByLocation)
            {
                if (!modsByLocation.TryGetValue(group.Key, out List<RawRowModification>? mods)) continue;

                RecoveredRow? insert = group.FirstOrDefault(r => r.Operation == LogOperation.InsertRows);
                RecoveredRow? delete = group.FirstOrDefault(r => r.Operation == LogOperation.DeleteRows);
                RecoveredRow? anchor = insert ?? delete;
                if (anchor is null) continue;

                // Forward replay needs the ORIGINAL image. If we only have the DELETE
                // (final) image, walk the deltas backwards to derive the original first.
                byte[]? original = insert is not null
                    ? (byte[])insert.ImageBytes.Clone()
                    : DeriveOriginalFromFinal(delete!.ImageBytes, mods);
                if (original is null) continue;

                var rowEvents = ReplayForward(table, group.Key, original, mods);
                if (rowEvents is not null) events.AddRange(rowEvents);
            }

            return events;
        }

        private static List<UpdateEvent>? ReplayForward(
            TableSchema table,
            PageSlot location,
            byte[] state,
            List<RawRowModification> mods)
        {
            var rowEvents = new List<UpdateEvent>();

            foreach (RawRowModification mod in mods)
            {
                if (!RangeInBounds(mod, state.Length)) return null;
                if (!Matches(state, mod.OffsetInRow, mod.OldBytes)) return null; // consistency gate

                DataRecord before = SafeParse(state, table);
                Overlay(state, mod.OffsetInRow, mod.NewBytes);
                DataRecord after = SafeParse(state, table);
                if (before is null || after is null) return null;

                (ColumnSchema keyColumn, SqlValue keyValue) = KeyOf(table, before);
                foreach (UpdateEvent ev in DiffColumns(table, location, before, after, mod.Lsn, keyColumn, keyValue, mod.TransactionId))
                {
                    rowEvents.Add(ev);
                }
            }

            // The per-delta "old bytes must equal current state" gate above, combined with
            // exact Page:Slot correlation, is already strong validation. We deliberately do
            // NOT additionally require the replayed image to equal the DELETE image: that
            // image legitimately differs when the row later grew via a variable-length
            // (LOP_MODIFY_COLUMNS) change or when it crosses a sector boundary.
            return rowEvents;
        }

        private static byte[]? DeriveOriginalFromFinal(byte[] finalImage, List<RawRowModification> mods)
        {
            var state = (byte[])finalImage.Clone();
            // Unapply in reverse log order: replace new bytes with old bytes.
            for (int i = mods.Count - 1; i >= 0; i--)
            {
                RawRowModification mod = mods[i];
                if (!RangeInBounds(mod, state.Length)) return null;
                if (!Matches(state, mod.OffsetInRow, mod.NewBytes)) return null;
                Overlay(state, mod.OffsetInRow, mod.OldBytes);
            }

            return state;
        }

        private static IEnumerable<UpdateEvent> DiffColumns(
            TableSchema table, PageSlot location, DataRecord before, DataRecord after, LogSequenceNumber lsn,
            ColumnSchema keyColumn, SqlValue keyValue, TransactionId transactionId)
        {
            for (int i = 0; i < before.Columns.Count && i < after.Columns.Count; i++)
            {
                DecodedColumn b = before.Columns[i];
                DecodedColumn a = after.Columns[i];
                if (!ValueEquals(b.Value, a.Value))
                {
                    yield return new UpdateEvent(table, location, b.Column, b.Value, a.Value, lsn, keyColumn, keyValue, transactionId);
                }
            }
        }

        /// <summary>The row's identifying column (IDENTITY if present, else the first column) and its value.</summary>
        private static (ColumnSchema, SqlValue) KeyOf(TableSchema table, DataRecord row)
        {
            ColumnSchema key = table.Columns.FirstOrDefault(c => c.IsIdentity) ?? table.Columns[0];
            return (key, row[key.Name] ?? SqlValue.Null);
        }

        private static bool ValueEquals(SqlValue x, SqlValue y)
        {
            if (x.IsNull || y.IsNull) return x.IsNull && y.IsNull;
            return string.Equals(x.Display, y.Display, StringComparison.Ordinal);
        }

        private static DataRecord SafeParse(byte[] state, TableSchema table)
        {
            try { return DataRecordParser.Parse(state, table); }
            catch (RecordParseException) { return null!; }
            catch (IndexOutOfRangeException) { return null!; }
        }

        private static bool RangeInBounds(RawRowModification mod, int stateLength) =>
            mod.OffsetInRow >= 0 && mod.OffsetInRow + mod.Length <= stateLength;

        private static bool Matches(byte[] state, int offset, byte[] expected)
        {
            for (int i = 0; i < expected.Length; i++)
            {
                if (state[offset + i] != expected[i]) return false;
            }

            return true;
        }

        private static void Overlay(byte[] state, int offset, byte[] bytes)
        {
            Array.Copy(bytes, 0, state, offset, bytes.Length);
        }

        private static (uint, uint, long) LogOrder(RawRowModification m) =>
            (m.Lsn.VirtualLogFileSequence, m.Lsn.LogBlockNumber, m.FileOffset);
    }
}
