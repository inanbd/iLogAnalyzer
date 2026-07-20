using System;
using System.Collections.Generic;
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
        public AnalysisResult AnalyzeFile(string path, ScanOptions? options = null)
        {
            TransactionLogFile log = TransactionLogFile.Open(path);
            return Analyze(log, options);
        }

        /// <summary>Scans an already-opened transaction log.</summary>
        public AnalysisResult Analyze(TransactionLogFile log, ScanOptions? options = null)
        {
            if (_tables.Count == 0)
            {
                throw new InvalidOperationException(
                    "No table schemas registered. Call AddTable(...) so the analyzer knows how to decode row images.");
            }

            var scanner = new LogScanner(_tables);
            IReadOnlyList<RecoveredRow> rows = scanner.Scan(log, options);
            IReadOnlyList<RawRowModification> mods = scanner.ScanModifications(log.Bytes.Span);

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

            return new AnalysisResult(log, rows, updates);
        }
    }

    /// <summary>The outcome of a log analysis: the recovered row changes plus quick roll-ups.</summary>
    public sealed class AnalysisResult
    {
        public AnalysisResult(TransactionLogFile log, IReadOnlyList<RecoveredRow> rows, IReadOnlyList<UpdateEvent>? updates = null)
        {
            Log = log;
            Rows = rows;
            Updates = updates ?? System.Array.Empty<UpdateEvent>();
        }

        public TransactionLogFile Log { get; }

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
