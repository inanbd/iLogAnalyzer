using System;
using System.Globalization;

namespace SqlLogAnalyzer.Core.TypeSystem
{
    /// <summary>
    /// A single decoded column value: the underlying CLR object plus a canonical,
    /// culture-invariant text rendering suitable for a grid cell or a reconstructed
    /// T-SQL literal.
    /// </summary>
    public readonly struct SqlValue
    {
        private SqlValue(object? clrValue, string display, bool isNull, bool isUnsupported, bool isNotStored = false)
        {
            ClrValue = clrValue;
            Display = display;
            IsNull = isNull;
            IsUnsupported = isUnsupported;
            IsNotStored = isNotStored;
        }

        /// <summary>The decoded .NET value (e.g. <see cref="int"/>, <see cref="string"/>, <see cref="DateTime"/>), or null.</summary>
        public object? ClrValue { get; }

        /// <summary>A human-readable rendering. For NULL this is the literal text <c>NULL</c>.</summary>
        public string Display { get; }

        /// <summary>True when the column held a SQL NULL.</summary>
        public bool IsNull { get; }

        /// <summary>True when the decoder could not interpret the bytes (e.g. an off-row LOB pointer).</summary>
        public bool IsUnsupported { get; }

        /// <summary>
        /// True when the column has no slot at all in this row image, because the row was
        /// written before an <c>ALTER TABLE ... ADD COLUMN</c> that created it. This is
        /// emphatically not the same as NULL: the row simply predates the column, and SQL
        /// Server would serve the column's default (or NULL) from metadata when reading it.
        /// Restoring such a row must omit the column so the table's own default applies.
        /// </summary>
        public bool IsNotStored { get; }

        public static readonly SqlValue Null = new SqlValue(null, "NULL", isNull: true, isUnsupported: false);

        /// <summary>A column that postdates this row image; see <see cref="IsNotStored"/>.</summary>
        public static readonly SqlValue NotStored =
            new SqlValue(null, "<not in row>", isNull: false, isUnsupported: false, isNotStored: true);

        public static SqlValue From(object clrValue, string display)
            => new SqlValue(clrValue, display, isNull: false, isUnsupported: false);

        public static SqlValue Unsupported(string reason)
            => new SqlValue(null, "<" + reason + ">", isNull: false, isUnsupported: true);

        /// <summary>
        /// Renders this value as a T-SQL literal for INSERT/UNDO script generation
        /// (e.g. <c>N'O''Brien'</c>, <c>0x00FF</c>, <c>NULL</c>).
        /// </summary>
        public string ToSqlLiteral()
        {
            if (IsNull) return "NULL";
            if (IsNotStored) return "DEFAULT";
            if (IsUnsupported) return "NULL /* unsupported value */";

            switch (ClrValue)
            {
                case null:
                    return "NULL";
                case SqlNumericText numeric:
                    return numeric.Text; // exact numeric literal, must stay unquoted
                case string s:
                    return "N'" + s.Replace("'", "''") + "'";
                case bool b:
                    return b ? "1" : "0";
                case byte[] bytes:
                    return "0x" + BitConverter.ToString(bytes).Replace("-", string.Empty);
                case DateTime:
                case DateTimeOffset:
                case TimeSpan:
                    // Display already carries the type-appropriate precision/format
                    // (e.g. smalldatetime has no fractional seconds, datetime has 3,
                    // datetime2 has 7). Reformatting to a fixed precision would produce a
                    // string SQL Server rejects for the narrower types, so quote Display.
                    return "'" + Display + "'";
                case Guid g:
                    return "'" + g.ToString("D", CultureInfo.InvariantCulture) + "'";
                case decimal dec:
                    return dec.ToString(CultureInfo.InvariantCulture);
                case float f:
                    return f.ToString("R", CultureInfo.InvariantCulture);
                case double d:
                    return d.ToString("R", CultureInfo.InvariantCulture);
                default:
                    return Convert.ToString(ClrValue, CultureInfo.InvariantCulture) ?? "NULL";
            }
        }

        public override string ToString() => Display;
    }

    /// <summary>
    /// A numeric value whose magnitude exceeds <see cref="System.Decimal"/> (e.g. a
    /// decimal(38,10) with more than 28 significant digits), carried as its exact
    /// decimal string. Kept distinct from <see cref="string"/> so T-SQL rendering emits
    /// it unquoted and full precision survives round trips.
    /// </summary>
    public sealed class SqlNumericText
    {
        public SqlNumericText(string text)
        {
            Text = text ?? throw new ArgumentNullException(nameof(text));
        }

        public string Text { get; }

        public override string ToString() => Text;
    }
}
