using System;
using System.Collections.Generic;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Decides which of a table's physical layouts a given row image was written with.
    ///
    /// A record announces its own shape in two places: the <c>ushort</c> at offset 2 is the
    /// end of its fixed-length region, and the <c>ushort</c> at that position is the number
    /// of columns the row was written with. Together these separate the layouts an
    /// <c>ALTER TABLE</c> produces, because the two DDL operations move them differently:
    /// <c>DROP COLUMN</c> changes neither (the slot stays reserved), while <c>ADD COLUMN</c>
    /// raises the column count and, for a fixed-length type, the fixed-region size too.
    /// The count therefore never falls, so no two layouts in one history collide.
    /// </summary>
    public static class TableLayoutSelector
    {
        /// <summary>The value SQL Server stores at record offset 2: the end of the fixed-length region.</summary>
        public static int FixedRegionEnd(TableSchema table)
        {
            if (table == null) throw new ArgumentNullException(nameof(table));

            int end = 4; // 2 status bytes + 2 length bytes
            int bitRun = 8;
            foreach (ColumnSchema c in table.Columns)
            {
                if (c.DataType == SqlDataType.Bit)
                {
                    // Consecutive bit columns share a byte; a non-bit column ends the run.
                    if (bitRun >= 8) { end += 1; bitRun = 0; }
                    bitRun++;
                }
                else if (c.IsFixedLength)
                {
                    bitRun = 8;
                    end += c.FixedLength;
                }
                else
                {
                    bitRun = 8;
                }
            }

            return end;
        }

        /// <summary>
        /// Picks the layout that wrote <paramref name="image"/>, or null if none is even
        /// the right size.
        /// </summary>
        /// <param name="layoutUncertain">
        /// True when only the fixed-region size matched and the column count did not: the
        /// row was written under a layout that was not supplied, so the returned schema is
        /// a best-effort approximation and columns past the divergence may be misread.
        /// </param>
        public static TableSchema? Select(
            IReadOnlyList<TableSchema> layouts, ReadOnlySpan<byte> image, out bool layoutUncertain)
        {
            layoutUncertain = false;
            if (layouts == null) throw new ArgumentNullException(nameof(layouts));
            if (image.Length < 6) return null;

            int fixedEnd = image[2] | (image[3] << 8);
            if (fixedEnd + 2 > image.Length) return null;
            int columns = image[fixedEnd] | (image[fixedEnd + 1] << 8);

            TableSchema? fallback = null;
            foreach (TableSchema layout in layouts)
            {
                if (FixedRegionEnd(layout) != fixedEnd) continue;
                if (layout.Columns.Count == columns) return layout;
                fallback ??= layout;
            }

            layoutUncertain = fallback != null;
            return fallback;
        }

        /// <summary>
        /// The same rule against precomputed layout metrics, for the scan hot path.
        /// Returns the index of the chosen layout, or -1 when none matched.
        /// </summary>
        internal static int Match(
            int[] fixedEnds, int[] columnCounts, int fixedEnd, int columns, out bool layoutUncertain)
        {
            int fallback = -1;
            for (int i = 0; i < fixedEnds.Length; i++)
            {
                if (fixedEnds[i] != fixedEnd) continue;
                if (columnCounts[i] == columns)
                {
                    layoutUncertain = false;
                    return i;
                }

                if (fallback < 0) fallback = i;
            }

            layoutUncertain = fallback >= 0;
            return fallback;
        }
    }
}
