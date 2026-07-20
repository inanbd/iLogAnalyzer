using System;
using System.Collections.Generic;
using System.Linq;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// The top-level entry point for analyzing a transaction log file. Give it the
    /// tables you want to recover (their schemas) and it returns the DML row changes it
    /// finds, ready for preview or recovery-script generation.
    /// </summary>
    public sealed class LogAnalyzer
    {
        private readonly List<TableSchema> _tables = new List<TableSchema>();

        /// <summary>Registers a table schema the analyzer should look for.</summary>
        public LogAnalyzer AddTable(TableSchema schema)
        {
            if (schema == null) throw new ArgumentNullException(nameof(schema));
            _tables.Add(schema);
            return this;
        }

        /// <summary>Registers several table schemas at once.</summary>
        public LogAnalyzer AddTables(IEnumerable<TableSchema> schemas)
        {
            foreach (TableSchema s in schemas) AddTable(s);
            return this;
        }

        /// <summary>Opens and scans a transaction log file (.ldf) or log backup (.trn).</summary>
        public AnalysisResult AnalyzeFile(
            string path,
            ScanOptions? options = null,
            IProgress<ScanProgress>? progress = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            TransactionLogFile log = TransactionLogFile.Open(path);
            return Analyze(log, options, progress, cancellationToken);
        }

        /// <summary>Scans an already-opened transaction log.</summary>
        public AnalysisResult Analyze(
            TransactionLogFile log,
            ScanOptions? options = null,
            IProgress<ScanProgress>? progress = null,
            System.Threading.CancellationToken cancellationToken = default)
        {
            if (_tables.Count == 0)
            {
                throw new InvalidOperationException(
                    "No table schemas registered. Call AddTable(...) so the analyzer knows how to decode row images.");
            }

            options ??= new ScanOptions();
            var scanner = new LogScanner(_tables);

            // One pass over the log (streamed in windows for large files), collecting row
            // images, UPDATE deltas and transaction metadata together.
            RawScanResult scan = scanner.ScanAll(log, options, progress, cancellationToken);
            IReadOnlyList<RecoveredRow> rows = scan.Rows;
            IReadOnlyList<RawRowModification> mods = scan.Modifications;
            IReadOnlyDictionary<TransactionId, TransactionInfo> transactions = scan.Transactions;

            var updates = new List<UpdateEvent>();
            foreach (TableSchema table in _tables)
            {
                var tableRows = new List<RecoveredRow>();
                foreach (RecoveredRow r in rows)
                {
                    if (ReferenceEquals(r.Table, table)) tableRows.Add(r);
                }

                updates.AddRange(RowReconstructor.Reconstruct(table, tableRows, mods));
            }

            // Optional date-range filter, keyed off each change's transaction begin time.
            if (options.FromTime is not null || options.ToTime is not null)
            {
                rows = FilterByTime(rows, r => r.TransactionId, options, transactions);
                updates = FilterByTime(updates, u => u.TransactionId, options, transactions).ToList();
            }

            return new AnalysisResult(log, rows, updates, transactions);
        }

        private static List<T> FilterByTime<T>(
            IEnumerable<T> items,
            Func<T, TransactionId> idOf,
            ScanOptions options,
            IReadOnlyDictionary<TransactionId, TransactionInfo> transactions)
        {
            var kept = new List<T>();
            foreach (T item in items)
            {
                DateTime? time = transactions.TryGetValue(idOf(item), out TransactionInfo? tx) ? tx.BeginTime : null;
                if (time is null) continue; // no time known -> excluded when a time filter is active
                if (options.FromTime is not null && time < options.FromTime) continue;
                if (options.ToTime is not null && time > options.ToTime) continue;
                kept.Add(item);
            }

            return kept;
        }
    }

    /// <summary>The outcome of a log analysis: the recovered row changes plus quick roll-ups.</summary>
    public sealed class AnalysisResult
    {
        public AnalysisResult(
            TransactionLogFile log,
            IReadOnlyList<RecoveredRow> rows,
            IReadOnlyList<UpdateEvent>? updates = null,
            IReadOnlyDictionary<TransactionId, TransactionInfo>? transactions = null)
        {
            Log = log;
            Rows = rows;
            Updates = updates ?? System.Array.Empty<UpdateEvent>();
            Transactions = transactions ?? new Dictionary<TransactionId, TransactionInfo>();
        }

        public TransactionLogFile Log { get; }

        /// <summary>Transaction metadata (begin time, SPID, name) keyed by transaction id.</summary>
        public IReadOnlyDictionary<TransactionId, TransactionInfo> Transactions { get; }

        /// <summary>The transaction that produced a change, or null if its begin record was not found.</summary>
        public TransactionInfo? TransactionFor(TransactionId id) =>
            Transactions.TryGetValue(id, out TransactionInfo? tx) ? tx : null;

        /// <summary>All reconstructed INSERT/DELETE row images, in the order they appear in the log.</summary>
        public IReadOnlyList<RecoveredRow> Rows { get; }

        /// <summary>Column value changes reconstructed from UPDATE (LOP_MODIFY_ROW) records.</summary>
        public IReadOnlyList<UpdateEvent> Updates { get; }

        public int InsertCount => Count(LogOperation.InsertRows);
        public int DeleteCount => Count(LogOperation.DeleteRows);
        public int UpdateCount => Updates.Count;

        /// <summary>The subset that were DELETEs (the rows recoverable via BuildRestoreDeletedScript).</summary>
        public IEnumerable<RecoveredRow> DeletedRows
        {
            get
            {
                foreach (RecoveredRow r in Rows)
                {
                    if (r.Operation == LogOperation.DeleteRows) yield return r;
                }
            }
        }

        private int Count(LogOperation op)
        {
            int n = 0;
            foreach (RecoveredRow r in Rows)
            {
                if (r.Operation == op) n++;
            }

            return n;
        }
    }
}
