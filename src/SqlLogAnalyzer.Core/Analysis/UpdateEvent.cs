using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Core.TypeSystem;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// One column value change reconstructed from a <c>LOP_MODIFY_ROW</c> delta applied to
    /// the row's full image: which column changed, its value before and after, and where.
    /// </summary>
    public sealed class UpdateEvent
    {
        public UpdateEvent(
            TableSchema table,
            PageSlot location,
            ColumnSchema column,
            SqlValue oldValue,
            SqlValue newValue,
            LogSequenceNumber lsn,
            ColumnSchema keyColumn,
            SqlValue keyValue,
            TransactionId transactionId = default)
        {
            Table = table;
            Location = location;
            Column = column;
            OldValue = oldValue;
            NewValue = newValue;
            Lsn = lsn;
            KeyColumn = keyColumn;
            KeyValue = keyValue;
            TransactionId = transactionId;
        }

        public TableSchema Table { get; }
        public PageSlot Location { get; }
        public ColumnSchema Column { get; }
        public SqlValue OldValue { get; }
        public SqlValue NewValue { get; }
        public LogSequenceNumber Lsn { get; }

        /// <summary>A column that identifies the row (the IDENTITY / first column) for a WHERE clause.</summary>
        public ColumnSchema KeyColumn { get; }

        /// <summary>The row's key value (assumed stable across the update).</summary>
        public SqlValue KeyValue { get; }

        /// <summary>The transaction that made this change.</summary>
        public TransactionId TransactionId { get; }

        public override string ToString() =>
            $"{Table.QualifiedName}.{Column.Name}: {OldValue.Display} -> {NewValue.Display}";
    }
}
