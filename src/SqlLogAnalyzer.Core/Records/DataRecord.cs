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
            int byteLength,
            int structuralEnd = 0)
        {
            RecordType = recordType;
            DeclaredColumnCount = declaredColumnCount;
            ByteLength = byteLength;
            StructuralEnd = structuralEnd;
            _columns = new ReadOnlyCollection<DecodedColumn>(columns);
        }

        /// <summary>The physical record kind (Primary, GhostData, ...).</summary>
        public RecordType RecordType { get; }

        /// <summary>The column count stored in the record itself (may differ from the schema if the table was altered).</summary>
        public ushort DeclaredColumnCount { get; }

        /// <summary>The total on-disk byte length of the decoded record image.</summary>
        public int ByteLength { get; }

        /// <summary>
        /// The offset the record is guaranteed to reach based on its structure alone —
        /// the end of the variable-column offset array (or of the NULL bitmap when there
        /// are no variable columns). Derived from counts rather than from a stored offset,
        /// so it stays meaningful when <see cref="ByteLength"/> has been corrupted.
        /// </summary>
        public int StructuralEnd { get; }

        /// <summary>
        /// The record's extent, taking the larger of the stored length and the length its
        /// own structure implies. A stored length below <see cref="StructuralEnd"/> is
        /// impossible in an intact record, so this is the safe span to treat as "the row".
        /// </summary>
        public int Extent => ByteLength > StructuralEnd ? ByteLength : StructuralEnd;

        /// <summary>
        /// True when the record's stored length contradicts its own structure — the row
        /// image is damaged (a torn-write stamp landing on the offset array will do it) or
        /// these bytes are not the record they appear to be.
        /// </summary>
        public bool LengthIsInconsistent => ByteLength < StructuralEnd;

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
