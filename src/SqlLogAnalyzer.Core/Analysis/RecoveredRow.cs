using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// One DML row change reconstructed from the transaction log: the operation, the
    /// table it hit, the decoded row image, and the log address it came from.
    /// </summary>
    public sealed class RecoveredRow
    {
        public RecoveredRow(
            LogOperation operation,
            TableSchema table,
            DataRecord row,
            LogSequenceNumber lsn,
            long fileOffset,
            PageSlot location = default,
            bool spansSectorBoundary = false,
            byte[]? imageBytes = null,
            TransactionId transactionId = default,
            bool layoutUncertain = false)
        {
            LayoutUncertain = layoutUncertain;
            Operation = operation;
            Table = table;
            Row = row;
            Lsn = lsn;
            FileOffset = fileOffset;
            Location = location;
            SpansSectorBoundary = spansSectorBoundary;
            ImageBytes = imageBytes ?? System.Array.Empty<byte>();
            TransactionId = transactionId;
        }

        public LogOperation Operation { get; }
        public TableSchema Table { get; }
        public DataRecord Row { get; }
        public LogSequenceNumber Lsn { get; }

        /// <summary>The row's physical address (file:page:slot), used to correlate its log records.</summary>
        public PageSlot Location { get; }

        /// <summary>The raw physical record bytes of the row image (used to overlay UPDATE deltas).</summary>
        public byte[] ImageBytes { get; }

        /// <summary>The transaction that made this change (correlate with <see cref="AnalysisResult.Transactions"/>).</summary>
        public TransactionId TransactionId { get; }

        /// <summary>Byte offset of the row image within the log file (useful for diagnostics).</summary>
        public long FileOffset { get; }

        /// <summary>
        /// True when the row image crosses a 512-byte sector boundary. SQL Server stamps
        /// the first byte of each sector for torn-write detection, so exactly one content
        /// byte per crossed boundary is unreliable in a raw scan. Treat such rows as
        /// "verify before use".
        /// </summary>
        public bool SpansSectorBoundary { get; }

        /// <summary>
        /// True when no registered layout matched this row image exactly: the fixed-region
        /// size lined up but the record's own column count did not, so the row was written
        /// under a layout the analyzer has not been told about — typically a schema version
        /// missing from the DDL it was given. The row is still decoded on a best-effort
        /// basis, but columns after the point where the layouts diverge may be read from
        /// the wrong bytes. Treat such a row as "verify before use".
        /// </summary>
        public bool LayoutUncertain { get; }

        /// <summary>The SQL verb this change represents (INSERT / DELETE / UPDATE).</summary>
        public string Verb => LogOperations.SqlVerb(Operation);

        public override string ToString() =>
            $"{Lsn}  {LogOperations.Name(Operation),-16} {Table.DisplayName}";
    }
}
