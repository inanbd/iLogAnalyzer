using System.Collections.Generic;
using System.Collections.ObjectModel;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Core.TypeSystem;

namespace SqlLogAnalyzer.Core.Records
{
    /// <summary>One decoded column: the schema it came from and its decoded value.</summary>
    public sealed class DecodedColumn
    {
        public DecodedColumn(ColumnSchema column, SqlValue value)
        {
            Column = column;
            Value = value;
        }

        public ColumnSchema Column { get; }
        public SqlValue Value { get; }
        public string Name => Column.Name;

        public override string ToString() => $"{Name} = {Value.Display}";
    }

    /// <summary>
    /// The result of decoding one physical record (row image) against a table schema.
    /// </summary>
    public sealed class DataRecord
    {
        private readonly ReadOnlyCollection<DecodedColumn> _columns;

        public DataRecord(
            RecordType recordType,
            IList<DecodedColumn> columns,
            ushort declaredColumnCount,
            int byteLength)
        {
            RecordType = recordType;
            DeclaredColumnCount = declaredColumnCount;
            ByteLength = byteLength;
            _columns = new ReadOnlyCollection<DecodedColumn>(columns);
        }

        /// <summary>The physical record kind (Primary, GhostData, ...).</summary>
        public RecordType RecordType { get; }

        /// <summary>The column count stored in the record itself (may differ from the schema if the table was altered).</summary>
        public ushort DeclaredColumnCount { get; }

        /// <summary>The total on-disk byte length of the decoded record image.</summary>
        public int ByteLength { get; }

        /// <summary>Decoded columns in schema order.</summary>
        public IReadOnlyList<DecodedColumn> Columns => _columns;

        /// <summary>Looks up a decoded value by column name (case-insensitive), or null if absent.</summary>
        public SqlValue? this[string columnName]
        {
            get
            {
                foreach (var c in _columns)
                {
                    if (string.Equals(c.Name, columnName, System.StringComparison.OrdinalIgnoreCase))
                    {
                        return c.Value;
                    }
                }

                return null;
            }
        }
    }
}
