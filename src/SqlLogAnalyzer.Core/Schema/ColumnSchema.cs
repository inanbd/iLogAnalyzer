using System;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Describes a single column of a table exactly as SQL Server would lay it out
    /// physically. The record decoder needs three things from every column: whether
    /// it is stored in the fixed-length region or the variable-length region, how many
    /// bytes it occupies when fixed, and enough type metadata (precision / scale) to
    /// interpret those bytes.
    /// </summary>
    public sealed class ColumnSchema
    {
        public ColumnSchema(
            string name,
            SqlDataType dataType,
            int ordinal,
            bool isNullable = true,
            int maxLength = 0,
            byte precision = 0,
            byte scale = 0,
            bool isIdentity = false,
            bool isDropped = false)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            DataType = dataType;
            Ordinal = ordinal;
            IsNullable = isNullable;
            MaxLength = maxLength;
            Precision = precision;
            Scale = scale;
            IsIdentity = isIdentity;
            IsDropped = isDropped;
        }

        /// <summary>Column name.</summary>
        public string Name { get; }

        /// <summary>SQL Server system data type.</summary>
        public SqlDataType DataType { get; }

        /// <summary>
        /// Zero-based physical column ordinal. This is the index used against the
        /// record's NULL bitmap, so it must reflect the on-disk column order.
        /// </summary>
        public int Ordinal { get; }

        /// <summary>Whether the column allows NULLs (informational; the NULL bitmap is authoritative).</summary>
        public bool IsNullable { get; }

        /// <summary>
        /// Declared maximum length in bytes for the string/binary types
        /// (e.g. <c>char(10)</c> =&gt; 10, <c>nchar(10)</c> =&gt; 20). Use -1 for the MAX types.
        /// </summary>
        public int MaxLength { get; }

        /// <summary>Precision for decimal / numeric.</summary>
        public byte Precision { get; }

        /// <summary>Scale for decimal / numeric / time / datetime2 / datetimeoffset.</summary>
        public byte Scale { get; }

        /// <summary>
        /// True when the column is an IDENTITY column. Purely metadata — identity has no
        /// effect on the physical record layout — but recovery scripts need it to know
        /// whether restoring original key values requires SET IDENTITY_INSERT.
        /// </summary>
        public bool IsIdentity { get; }

        /// <summary>
        /// True when the column has been removed by <c>ALTER TABLE ... DROP COLUMN</c> but
        /// its storage is still reserved in the record.
        ///
        /// Dropping a column is a metadata-only operation: SQL Server stops exposing the
        /// column but does NOT rewrite existing rows or reclaim the space, so a
        /// fixed-length column keeps its byte range, a variable-length column keeps its
        /// ordinal in the variable-column array, and either way it keeps its NULL-bitmap
        /// bit — until the table or its clustered index is rebuilt. The decoder must
        /// therefore keep stepping over the slot, or every column after it is misread.
        /// The value is still decoded (rows written before the drop hold real data there),
        /// but it cannot be restored into the table, which no longer has the column.
        /// </summary>
        public bool IsDropped { get; }

        /// <summary>
        /// True when the column is stored in the fixed-length portion of the record.
        /// Fixed types always occupy their full width even when the value is NULL.
        /// </summary>
        public bool IsFixedLength => !IsVariableLength;

        /// <summary>True when the column is stored in the variable-length portion of the record.</summary>
        public bool IsVariableLength
        {
            get
            {
                switch (DataType)
                {
                    case SqlDataType.VarChar:
                    case SqlDataType.NVarChar:
                    case SqlDataType.VarBinary:
                    case SqlDataType.Text:
                    case SqlDataType.NText:
                    case SqlDataType.Image:
                    case SqlDataType.Xml:
                    case SqlDataType.SqlVariant:
                        return true;
                    default:
                        return false;
                }
            }
        }

        /// <summary>
        /// Number of bytes this column occupies in the fixed-length region.
        /// Only meaningful when <see cref="IsFixedLength"/> is true.
        /// </summary>
        public int FixedLength
        {
            get
            {
                switch (DataType)
                {
                    case SqlDataType.Bit: return 1; // bit-packed; see DataRecordParser
                    case SqlDataType.TinyInt: return 1;
                    case SqlDataType.SmallInt: return 2;
                    case SqlDataType.Int: return 4;
                    case SqlDataType.BigInt: return 8;
                    case SqlDataType.Real: return 4;
                    case SqlDataType.Float: return 8;
                    case SqlDataType.SmallMoney: return 4;
                    case SqlDataType.Money: return 8;
                    case SqlDataType.SmallDateTime: return 4;
                    case SqlDataType.DateTime: return 8;
                    case SqlDataType.Date: return 3;
                    case SqlDataType.Time: return TemporalStorageLength(Scale);
                    case SqlDataType.DateTime2: return 3 + TemporalStorageLength(Scale);
                    case SqlDataType.DateTimeOffset: return 3 + TemporalStorageLength(Scale) + 2;
                    case SqlDataType.UniqueIdentifier: return 16;
                    case SqlDataType.Decimal:
                    case SqlDataType.Numeric: return DecimalStorageLength(Precision);
                    case SqlDataType.Char: return MaxLength;   // 1 byte / char
                    case SqlDataType.NChar: return MaxLength;  // MaxLength already counts bytes (2/char)
                    case SqlDataType.Binary: return MaxLength;
                    default: return 0;
                }
            }
        }

        /// <summary>Storage size of a <c>time(scale)</c> value (also the time portion of datetime2).</summary>
        public static int TemporalStorageLength(byte scale)
        {
            if (scale <= 2) return 3;
            if (scale <= 4) return 4;
            return 5; // scale 5-7
        }

        /// <summary>Storage size of a <c>decimal/numeric(precision)</c> value including the 1-byte sign.</summary>
        public static int DecimalStorageLength(byte precision)
        {
            if (precision <= 9) return 5;    // 1 sign + 4 mantissa
            if (precision <= 19) return 9;   // 1 sign + 8
            if (precision <= 28) return 13;  // 1 sign + 12
            return 17;                       // 1 sign + 16 (precision 29-38)
        }

        public override string ToString() => $"{Name} {DataType}" +
            (Precision > 0 ? $"({Precision},{Scale})" : MaxLength != 0 ? $"({MaxLength})" : string.Empty);
    }
}
