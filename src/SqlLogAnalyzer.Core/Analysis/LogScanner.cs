using System;
using System.Collections.Generic;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// Options controlling a raw transaction-log scan.
    /// </summary>
    public sealed class ScanOptions
    {
        /// <summary>Include INSERT operations in the results (default true).</summary>
        public bool IncludeInserts { get; set; } = true;

        /// <summary>Include DELETE operations in the results (default true).</summary>
        public bool IncludeDeletes { get; set; } = true;

        /// <summary>If set, only include changes whose transaction began at or after this time.</summary>
        public System.DateTime? FromTime { get; set; }

        /// <summary>If set, only include changes whose transaction began at or before this time.</summary>
        public System.DateTime? ToTime { get; set; }
    }

    /// <summary>
    /// Scans a raw transaction log for DML row images belonging to known tables.
    ///
    /// Approach (validated end-to-end against SQL Server 2022):
    ///   1. Walk the log body looking for a physical record whose fixed-length region
    ///      size (the ushort at record offset 2) matches a candidate table's layout and
    ///      whose status byte marks it a primary data record.
    ///   2. Confirm the find by locating the enclosing log-record header just before it:
    ///      a DML log record carries a fixed-length marker (0x003E) at header offset 2
    ///      and its operation code at header offset 22 (0x02 INSERT / 0x03 DELETE).
    ///      This both eliminates false positives and yields the operation + LSN.
    ///   3. Decode the row image with the validated <see cref="DataRecordParser"/>.
    /// </summary>
    public sealed class LogScanner
    {
        // Log-record header layout (offsets from the record start), verified empirically.
        private const int HdrFixedLenMarkerOffset = 2;   // ushort, == 0x003E for DML row records
        private const ushort HdrFixedLenMarker = 0x003E;
        private const int HdrCurrentLsnVlfOffset = 4;     // uint32
        private const int HdrCurrentLsnBlockOffset = 8;   // uint32
        // NB: header offset 12 holds the PREVIOUS record's slot (a back-link), not this
        // record's slot. The current slot is the record's ordinal among ALL records in
        // the block, which a targeted scan does not enumerate, so the LSN is reported at
        // block granularity (slot unresolved).
        private const int HdrTxIdLowOffset = 16;          // uint32  transaction id (low)  -- all record types
        private const int HdrTxIdHighOffset = 20;         // uint16  transaction id (high)
        private const int HdrPageNumberOffset = 24;       // uint32  data page number
        private const int HdrFileIdOffset = 28;           // uint16  data file id
        private const int HdrSlotOffset = 30;             // uint16  slot on the data page
        private const int HdrOperationOffset = 22;        // byte  (LogOperation)
        private const int HdrContextOffset = 23;          // byte  (== 0x01 for LCX_HEAP)
        private const int MaxHeaderToImageDistance = 160; // how far back the header may sit

        // LOP_MODIFY_ROW body layout (offsets from the record start), verified empirically
        // for single‑region heap modifications (Num Elements == 6).
        private const int ModOffsetInRowOffset = 56;      // uint16  byte offset within the row
        private const int ModLengthOffset = 58;           // uint16  length of the changed region
        private const int ModOldBytesOffset = 76;         // old bytes start here; new bytes at +RoundUpTo4(len)
        private const byte ContextHeap = 0x01;

        // LOP_BEGIN_XACT layout (offsets from the record start), verified empirically.
        private const ushort BeginXactMarker = 0x004C;    // fixed-length marker at offset 2
        private const int BeginSpidOffset = 24;           // uint16  session id (SPID)
        private const int BeginTimeOffset = 40;           // 8 bytes datetime (ticks then days)
        private const int BeginNameLenOffset = 78;        // uint16  transaction name length in bytes
        private const int BeginNameOffset = 84;           // UTF-16 transaction name

        private readonly IReadOnlyList<TableSchema> _tables;

        public LogScanner(IEnumerable<TableSchema> tables)
        {
            _tables = new List<TableSchema>(tables ?? throw new ArgumentNullException(nameof(tables)));
        }

        public IReadOnlyList<RecoveredRow> Scan(TransactionLogFile log, ScanOptions? options = null)
        {
            if (log == null) throw new ArgumentNullException(nameof(log));
            return Scan(log.Bytes.Span, options);
        }

        public IReadOnlyList<RecoveredRow> Scan(ReadOnlySpan<byte> data, ScanOptions? options = null)
        {
            options ??= new ScanOptions();
            var results = new List<RecoveredRow>();

            int start = data.Length > TransactionLogFile.HeaderPageSize ? TransactionLogFile.HeaderPageSize : 0;

            for (int p = start; p + 4 < data.Length; p++)
            {
                byte status = data[p];
                // Primary data record (record-type bits 1-3 == 0) with a NULL bitmap (bit 4).
                if ((status & 0x0E) != 0 || (status & 0x10) == 0)
                {
                    continue;
                }

                int fixedEnd = data[p + 2] | (data[p + 3] << 8);

                foreach (TableSchema table in _tables)
                {
                    if (fixedEnd != FixedRegionEnd(table)) continue;
                    if (p + fixedEnd + 2 > data.Length) continue;

                    if (!TryLocateHeader(data, p, out LogOperation op, out LogSequenceNumber lsn, out PageSlot location, out TransactionId txId))
                    {
                        continue;
                    }

                    if (op == LogOperation.InsertRows && !options.IncludeInserts) continue;
                    if (op == LogOperation.DeleteRows && !options.IncludeDeletes) continue;

                    DataRecord? record = TryDecode(data, p, table);
                    if (record == null) continue;

                    bool spansBoundary = CrossesSectorBoundary(p, record.ByteLength);
                    byte[] imageBytes = record.ByteLength > 0 && p + record.ByteLength <= data.Length
                        ? data.Slice(p, record.ByteLength).ToArray()
                        : System.Array.Empty<byte>();
                    results.Add(new RecoveredRow(op, table, record, lsn, p, location, spansBoundary, imageBytes, txId));
                    break; // a byte offset belongs to at most one table
                }
            }

            return results;
        }

        /// <summary>The value SQL Server stores at record offset 2: the end of the fixed-length region.</summary>
        private static int FixedRegionEnd(TableSchema table)
        {
            int end = 4; // 2 status bytes + 2 length bytes
            int bitRun = 8;
            foreach (ColumnSchema c in table.Columns)
            {
                if (c.DataType == SqlDataType.Bit)
                {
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

        private static bool TryLocateHeader(ReadOnlySpan<byte> data, int imageOffset, out LogOperation op, out LogSequenceNumber lsn, out PageSlot location, out TransactionId transactionId)
        {
            op = LogOperation.Unknown;
            lsn = default;
            location = default;
            transactionId = default;

            int lowest = Math.Max(0, imageOffset - MaxHeaderToImageDistance);
            for (int s = imageOffset - 24; s >= lowest; s--)
            {
                if (s < 0 || s + HdrSlotOffset + 2 > data.Length) continue;
                if (data[s + HdrFixedLenMarkerOffset] != (HdrFixedLenMarker & 0xFF)) continue;
                if (data[s + HdrFixedLenMarkerOffset + 1] != (HdrFixedLenMarker >> 8)) continue;
                if (data[s + HdrContextOffset] != ContextHeap) continue;

                byte code = data[s + HdrOperationOffset];
                if (code != (byte)LogOperation.InsertRows &&
                    code != (byte)LogOperation.DeleteRows &&
                    code != (byte)LogOperation.ModifyRow)
                {
                    continue;
                }

                op = (LogOperation)code;
                lsn = LogSequenceNumber.AtBlock(
                    ReadUInt32(data, s + HdrCurrentLsnVlfOffset),
                    ReadUInt32(data, s + HdrCurrentLsnBlockOffset));
                location = ReadPageSlot(data, s);
                transactionId = ReadTransactionId(data, s);
                return true;
            }

            return false;
        }

        private static PageSlot ReadPageSlot(ReadOnlySpan<byte> data, int headerStart) => new PageSlot(
            (ushort)(data[headerStart + HdrFileIdOffset] | (data[headerStart + HdrFileIdOffset + 1] << 8)),
            ReadUInt32(data, headerStart + HdrPageNumberOffset),
            (ushort)(data[headerStart + HdrSlotOffset] | (data[headerStart + HdrSlotOffset + 1] << 8)));

        private static TransactionId ReadTransactionId(ReadOnlySpan<byte> data, int headerStart) => new TransactionId(
            (ushort)(data[headerStart + HdrTxIdHighOffset] | (data[headerStart + HdrTxIdHighOffset + 1] << 8)),
            ReadUInt32(data, headerStart + HdrTxIdLowOffset));

        /// <summary>
        /// Finds LOP_BEGIN_XACT records and extracts each transaction's metadata: id, begin
        /// time, SPID and name. Correlate the results with a row's or delta's TransactionId.
        /// </summary>
        public IReadOnlyDictionary<TransactionId, TransactionInfo> ScanTransactions(ReadOnlySpan<byte> data)
        {
            var result = new Dictionary<TransactionId, TransactionInfo>();
            int start = data.Length > TransactionLogFile.HeaderPageSize ? TransactionLogFile.HeaderPageSize : 0;

            for (int s = start; s + BeginNameOffset + 2 < data.Length; s++)
            {
                if (data[s + HdrFixedLenMarkerOffset] != (BeginXactMarker & 0xFF)) continue;
                if (data[s + HdrFixedLenMarkerOffset + 1] != (BeginXactMarker >> 8)) continue;
                if (data[s + HdrOperationOffset] != (byte)LogOperation.BeginTransaction) continue;

                TransactionId id = ReadTransactionId(data, s);
                if (id.IsZero) continue;

                int spid = data[s + BeginSpidOffset] | (data[s + BeginSpidOffset + 1] << 8);
                DateTime? beginTime = TryReadBeginTime(data, s + BeginTimeOffset);
                string name = ReadName(data, s);

                // First begin record for a transaction id wins.
                if (!result.ContainsKey(id))
                {
                    result[id] = new TransactionInfo(id, beginTime, spid, name);
                }
            }

            return result;
        }

        private static DateTime? TryReadBeginTime(ReadOnlySpan<byte> data, int offset)
        {
            try
            {
                DateTime dt = TypeSystem.SqlTypeReader.ReadSqlDateTime(data.Slice(offset, 8));
                // Sanity-bound to reject noise that happens to match the header signature.
                return dt.Year >= 1990 && dt.Year <= 2200 ? dt : (DateTime?)null;
            }
            catch (Exception) { return null; }
        }

        private static string ReadName(ReadOnlySpan<byte> data, int headerStart)
        {
            int lenBytes = data[headerStart + BeginNameLenOffset] | (data[headerStart + BeginNameLenOffset + 1] << 8);
            int nameStart = headerStart + BeginNameOffset;
            if (lenBytes <= 0 || lenBytes > 256 || nameStart + lenBytes > data.Length) return string.Empty;
            return System.Text.Encoding.Unicode.GetString(data.Slice(nameStart, lenBytes).ToArray());
        }

        /// <summary>
        /// Finds LOP_MODIFY_ROW deltas in the log. These have no full row image, so they
        /// are located directly by their header signature (fixed-length marker, op 0x04,
        /// context LCX_HEAP) and their body is parsed for the changed byte range.
        /// Correlating a delta to a table happens later, via <see cref="RawRowModification.Location"/>.
        /// </summary>
        public IReadOnlyList<RawRowModification> ScanModifications(ReadOnlySpan<byte> data)
        {
            var results = new List<RawRowModification>();
            int start = data.Length > TransactionLogFile.HeaderPageSize ? TransactionLogFile.HeaderPageSize : 0;

            for (int s = start; s + ModOldBytesOffset < data.Length; s++)
            {
                if (data[s + HdrFixedLenMarkerOffset] != (HdrFixedLenMarker & 0xFF)) continue;
                if (data[s + HdrFixedLenMarkerOffset + 1] != (HdrFixedLenMarker >> 8)) continue;
                if (data[s + HdrOperationOffset] != (byte)LogOperation.ModifyRow) continue;
                if (data[s + HdrContextOffset] != ContextHeap) continue;

                int offsetInRow = data[s + ModOffsetInRowOffset] | (data[s + ModOffsetInRowOffset + 1] << 8);
                int length = data[s + ModLengthOffset] | (data[s + ModLengthOffset + 1] << 8);

                // Guard: a real row-column change is a small range at a plausible row offset.
                if (length <= 0 || length > 8060 || offsetInRow < 4 || offsetInRow > 8060) continue;

                int oldStart = s + ModOldBytesOffset;
                int newStart = oldStart + RoundUpTo4(length);
                if (newStart + length > data.Length) continue;

                byte[] oldBytes = data.Slice(oldStart, length).ToArray();
                byte[] newBytes = data.Slice(newStart, length).ToArray();
                var lsn = LogSequenceNumber.AtBlock(
                    ReadUInt32(data, s + HdrCurrentLsnVlfOffset),
                    ReadUInt32(data, s + HdrCurrentLsnBlockOffset));

                results.Add(new RawRowModification(ReadPageSlot(data, s), lsn, offsetInRow, oldBytes, newBytes, s, ReadTransactionId(data, s)));
            }

            return results;
        }

        private static int RoundUpTo4(int n) => (n + 3) & ~3;

        private static DataRecord? TryDecode(ReadOnlySpan<byte> data, int imageOffset, TableSchema table)
        {
            // Bound the image: from its start to the next record header or a reasonable cap.
            int max = Math.Min(data.Length - imageOffset, 8060); // max in-row record size
            try
            {
                return DataRecordParser.Parse(data.Slice(imageOffset, max), table);
            }
            catch (RecordParseException)
            {
                return null;
            }
            catch (IndexOutOfRangeException)
            {
                return null;
            }
        }

        /// <summary>
        /// True if the image at <paramref name="imageOffset"/> spanning <paramref name="length"/>
        /// bytes crosses a 512-byte sector boundary, where SQL Server has stamped a
        /// torn-write parity byte over one byte of content.
        /// </summary>
        private static bool CrossesSectorBoundary(int imageOffset, int length)
        {
            int sector = TransactionLogFile.SectorSize;
            long firstBoundaryAfter = ((imageOffset / sector) + 1L) * sector;
            return firstBoundaryAfter >= TransactionLogFile.HeaderPageSize
                   && firstBoundaryAfter < imageOffset + length;
        }

        private static uint ReadUInt32(ReadOnlySpan<byte> d, int p) =>
            (uint)(d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24));
    }
}
