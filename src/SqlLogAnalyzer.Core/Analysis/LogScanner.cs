using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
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
        public DateTime? FromTime { get; set; }

        /// <summary>If set, only include changes whose transaction began at or before this time.</summary>
        public DateTime? ToTime { get; set; }
    }

    /// <summary>The raw findings of a single pass over a transaction log.</summary>
    public sealed class RawScanResult
    {
        public List<RecoveredRow> Rows { get; } = new List<RecoveredRow>();
        public List<RawRowModification> Modifications { get; } = new List<RawRowModification>();
        public Dictionary<TransactionId, TransactionInfo> Transactions { get; } = new Dictionary<TransactionId, TransactionInfo>();
    }

    /// <summary>
    /// Scans a raw transaction log for DML row images belonging to known tables.
    ///
    /// Large files (up to hundreds of GB) are handled by scanning in bounded, overlapping
    /// windows read straight from disk — the whole file is never loaded into memory (which
    /// a byte[]/Span could not hold beyond ~2 GB anyway). Each window carries enough
    /// leading and trailing context that a record straddling a window boundary is still
    /// found exactly once. In-memory buffers (tests, small logs) scan directly.
    ///
    /// Approach (validated end-to-end against SQL Server 2022):
    ///   1. Walk the log body for a physical record whose fixed-length region size (the
    ///      ushort at record offset 2) matches a candidate table's layout and whose status
    ///      byte marks it a primary data record.
    ///   2. Confirm the find by locating the enclosing log-record header just before it
    ///      (fixed-length marker + operation code), which yields the operation, LSN,
    ///      Page:Slot and transaction id.
    ///   3. Decode the row image with the validated <see cref="DataRecordParser"/>.
    /// </summary>
    public sealed class LogScanner
    {
        // Log-record header layout (offsets from the record start), verified empirically.
        private const int HdrFixedLenMarkerOffset = 2;   // ushort, == 0x003E for DML row records
        private const ushort HdrFixedLenMarker = 0x003E;
        private const int HdrCurrentLsnVlfOffset = 4;     // uint32
        private const int HdrCurrentLsnBlockOffset = 8;   // uint32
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

        // Windowed file scanning. A window's candidate-start range is [win, win+WindowStep);
        // the mapped buffer also holds BackContext bytes before it (for the header back-scan)
        // and ForwardContext bytes after it (for the record body), so a record starting near
        // a window edge is fully readable and is emitted by exactly one window.
        private const int WindowStep = 64 * 1024 * 1024;  // 64 MB of candidate starts per read
        private const int BackContext = 512;              // >= MaxHeaderToImageDistance + header offset
        private const int ForwardContext = 128 * 1024;    // >= max record/modify body (~16 KB)

        private readonly IReadOnlyList<TableSchema> _tables;
        private readonly int[] _fixedEnds; // precomputed FixedRegionEnd per table (hot-path)
        private readonly int[] _columnCounts; // precomputed column count per table (hot-path)
        private int _windowStep = WindowStep;
        private int _forwardContext = ForwardContext;

        public LogScanner(IEnumerable<TableSchema> tables)
        {
            _tables = new List<TableSchema>(tables ?? throw new ArgumentNullException(nameof(tables)));
            _fixedEnds = new int[_tables.Count];
            _columnCounts = new int[_tables.Count];
            for (int i = 0; i < _tables.Count; i++)
            {
                _fixedEnds[i] = TableLayoutSelector.FixedRegionEnd(_tables[i]);
                _columnCounts[i] = _tables[i].Columns.Count;
            }
        }

        /// <summary>Test hook: shrink the scan window to force many window boundaries.</summary>
        internal void SetWindowForTesting(int windowStep, int forwardContext)
        {
            _windowStep = windowStep;
            _forwardContext = forwardContext;
        }

        // ---- Public entry points ------------------------------------------------------

        /// <summary>Scans a log (file-backed or in-memory) for images, modifications and transactions in one pass.</summary>
        public RawScanResult ScanAll(
            TransactionLogFile log,
            ScanOptions? options = null,
            IProgress<ScanProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            if (log == null) throw new ArgumentNullException(nameof(log));
            options ??= new ScanOptions();
            var acc = new RawScanResult();

            if (log.TryGetMemory(out ReadOnlyMemory<byte> memory))
            {
                progress?.Report(new ScanProgress(0, log.Length, 0, 0));
                ScanSpan(memory.Span, 0, ClampStart(memory.Length), memory.Length, options, acc);
                progress?.Report(new ScanProgress(log.Length, log.Length, acc.Rows.Count, acc.Modifications.Count));
            }
            else
            {
                ScanFileInWindows(log.FilePath, log.Length, options, acc, progress, cancellationToken);
            }

            return acc;
        }

        public IReadOnlyList<RecoveredRow> Scan(TransactionLogFile log, ScanOptions? options = null) =>
            ScanAll(log, options).Rows;

        public IReadOnlyList<RecoveredRow> Scan(ReadOnlySpan<byte> data, ScanOptions? options = null)
        {
            var results = new List<RecoveredRow>();
            ScanImagesInto(data, 0, ClampStart(data.Length), data.Length, options ?? new ScanOptions(), results);
            return results;
        }

        public IReadOnlyList<RawRowModification> ScanModifications(ReadOnlySpan<byte> data)
        {
            var results = new List<RawRowModification>();
            ScanModificationsInto(data, 0, ClampStart(data.Length), data.Length, results);
            return results;
        }

        public IReadOnlyDictionary<TransactionId, TransactionInfo> ScanTransactions(ReadOnlySpan<byte> data)
        {
            var result = new Dictionary<TransactionId, TransactionInfo>();
            ScanTransactionsInto(data, ClampStart(data.Length), data.Length, result);
            return result;
        }

        // ---- Window driver ------------------------------------------------------------

        private static int ClampStart(int spanLength) =>
            spanLength > TransactionLogFile.HeaderPageSize ? TransactionLogFile.HeaderPageSize : 0;

        private void ScanSpan(ReadOnlySpan<byte> span, long windowFileOffset, int from, int to, ScanOptions options, RawScanResult acc)
        {
            ScanImagesInto(span, windowFileOffset, from, to, options, acc.Rows);
            ScanModificationsInto(span, windowFileOffset, from, to, acc.Modifications);
            ScanTransactionsInto(span, from, to, acc.Transactions);
        }

        private void ScanFileInWindows(
            string path, long fileLength, ScanOptions options, RawScanResult acc,
            IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
        {
            int windowStep = _windowStep;
            var buffer = new byte[BackContext + windowStep + _forwardContext];
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                bufferSize: 1 << 20, FileOptions.SequentialScan);

            progress?.Report(new ScanProgress(0, fileLength, 0, 0));

            for (long win = TransactionLogFile.HeaderPageSize; win < fileLength; win += windowStep)
            {
                cancellationToken.ThrowIfCancellationRequested();

                long readStart = Math.Max(0, win - BackContext);
                long readEnd = Math.Min(fileLength, win + (long)windowStep + _forwardContext);
                int length = (int)(readEnd - readStart);

                fs.Seek(readStart, SeekOrigin.Begin);
                ReadFull(fs, buffer, length);

                var span = new ReadOnlySpan<byte>(buffer, 0, length);
                int from = (int)(win - readStart);
                int to = (int)(Math.Min(win + (long)windowStep, fileLength) - readStart);
                ScanSpan(span, readStart, from, to, options, acc);

                long scanned = Math.Min(win + (long)windowStep, fileLength);
                progress?.Report(new ScanProgress(scanned, fileLength, acc.Rows.Count, acc.Modifications.Count));
            }
        }

        private static void ReadFull(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) throw new EndOfStreamException("Unexpected end of transaction log while reading a scan window.");
                offset += n;
            }
        }

        // ---- Detectors (operate on one window; candidate starts limited to [from, to)) --

        private void ScanImagesInto(ReadOnlySpan<byte> data, long windowFileOffset, int from, int to, ScanOptions options, List<RecoveredRow> results)
        {
            for (int p = from; p < to; p++)
            {
                if (p + 4 >= data.Length) break;

                byte status = data[p];
                // Primary data record (record-type bits 1-3 == 0) with a NULL bitmap (bit 4).
                if ((status & 0x0E) != 0 || (status & 0x10) == 0) continue;

                int fixedEnd = data[p + 2] | (data[p + 3] << 8);
                if (p + fixedEnd + 2 > data.Length) continue;

                // The record carries its own column count right after the fixed region.
                // Together with the fixed-region size it identifies which registered layout
                // wrote this row — which is how rows written on either side of an ALTER
                // TABLE are told apart, since a dropped column keeps its slot (same size,
                // same count) while an added one grows both.
                int embeddedColumns = data[p + fixedEnd] | (data[p + fixedEnd + 1] << 8);

                // A fixed-size-only match (same size, different column count) is still
                // decoded — a near-miss schema recovers most columns — but is flagged.
                int match = TableLayoutSelector.Match(
                    _fixedEnds, _columnCounts, fixedEnd, embeddedColumns, out bool layoutUncertain);
                if (match < 0) continue;

                if (!TryLocateHeader(data, p, out LogOperation op, out LogSequenceNumber lsn, out PageSlot location, out TransactionId txId))
                {
                    continue;
                }

                if (op == LogOperation.InsertRows && !options.IncludeInserts) continue;
                if (op == LogOperation.DeleteRows && !options.IncludeDeletes) continue;

                TableSchema table = _tables[match];
                DataRecord? record = TryDecode(data, p, table);
                if (record == null) continue;

                long absoluteOffset = windowFileOffset + p;

                // Judge the sector-boundary risk on the record's true extent, not on its
                // stored length: a torn-write stamp that lands on the variable-offset array
                // shrinks the stored length, which would otherwise hide the very damage
                // this check exists to report. A record whose stored length contradicts its
                // structure is damaged by definition, so say so outright.
                int extent = record.Extent;
                bool spansBoundary = record.LengthIsInconsistent || CrossesSectorBoundary(absoluteOffset, extent);
                byte[] imageBytes = extent > 0 && p + extent <= data.Length
                    ? data.Slice(p, extent).ToArray()
                    : Array.Empty<byte>();
                results.Add(new RecoveredRow(
                    op, table, record, lsn, absoluteOffset, location, spansBoundary, imageBytes, txId, layoutUncertain));
            }
        }

        private static void ScanModificationsInto(ReadOnlySpan<byte> data, long windowFileOffset, int from, int to, List<RawRowModification> results)
        {
            for (int s = from; s < to; s++)
            {
                if (s + ModOldBytesOffset >= data.Length) break;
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

                results.Add(new RawRowModification(
                    ReadPageSlot(data, s), lsn, offsetInRow, oldBytes, newBytes, windowFileOffset + s, ReadTransactionId(data, s)));
            }
        }

        private static void ScanTransactionsInto(ReadOnlySpan<byte> data, int from, int to, IDictionary<TransactionId, TransactionInfo> result)
        {
            for (int s = from; s < to; s++)
            {
                if (s + BeginNameOffset + 2 >= data.Length) break;
                if (data[s + HdrFixedLenMarkerOffset] != (BeginXactMarker & 0xFF)) continue;
                if (data[s + HdrFixedLenMarkerOffset + 1] != (BeginXactMarker >> 8)) continue;
                if (data[s + HdrOperationOffset] != (byte)LogOperation.BeginTransaction) continue;

                TransactionId id = ReadTransactionId(data, s);
                if (id.IsZero || result.ContainsKey(id)) continue;

                int spid = data[s + BeginSpidOffset] | (data[s + BeginSpidOffset + 1] << 8);
                DateTime? beginTime = TryReadBeginTime(data, s + BeginTimeOffset);
                string name = ReadName(data, s);
                result[id] = new TransactionInfo(id, beginTime, spid, name);
            }
        }

        // ---- Shared helpers -----------------------------------------------------------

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

        private static DateTime? TryReadBeginTime(ReadOnlySpan<byte> data, int offset)
        {
            try
            {
                DateTime dt = TypeSystem.SqlTypeReader.ReadSqlDateTime(data.Slice(offset, 8));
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

        private static int RoundUpTo4(int n) => (n + 3) & ~3;

        private static DataRecord? TryDecode(ReadOnlySpan<byte> data, int imageOffset, TableSchema table)
        {
            int max = Math.Min(data.Length - imageOffset, 8060); // max in-row record size
            try
            {
                return DataRecordParser.Parse(data.Slice(imageOffset, max), table);
            }
            catch (RecordParseException) { return null; }
            catch (IndexOutOfRangeException) { return null; }
        }

        /// <summary>
        /// True if the image at the given absolute file offset crosses a 512-byte sector
        /// boundary, where SQL Server has stamped a torn-write parity byte over one content byte.
        /// </summary>
        private static bool CrossesSectorBoundary(long imageOffset, int length)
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
