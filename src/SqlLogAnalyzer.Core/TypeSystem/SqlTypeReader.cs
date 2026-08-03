using System;
using System.Globalization;
using System.Numerics;
using System.Text;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Core.TypeSystem
{
    /// <summary>
    /// Decodes the raw on-disk byte representation of a single column value into a
    /// <see cref="SqlValue"/>. All temporal / numeric epochs and encodings follow the
    /// SQL Server storage engine's documented physical formats.
    /// </summary>
    public static class SqlTypeReader
    {
        // SQL Server's datetime / smalldatetime day count is relative to 1900-01-01.
        private static readonly DateTime SqlEpoch1900 = new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
        // date / datetime2 day count is relative to 0001-01-01.
        private static readonly DateTime SqlEpoch0001 = new DateTime(1, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);

        /// <summary>
        /// Decodes a non-NULL column value. NULL handling belongs to the record decoder.
        ///
        /// Never throws. A raw log scan routinely offers bytes that are not in fact this
        /// column — a near-miss schema, a record from a different table with the same
        /// physical shape, or a row written under an older layout — and those bytes can
        /// be arbitrary. Such a column comes back as <see cref="SqlValue.Unsupported"/> so
        /// one bad column degrades that column alone instead of aborting the whole scan.
        /// </summary>
        public static SqlValue Decode(ColumnSchema column, ReadOnlySpan<byte> data)
        {
            try
            {
                return DecodeCore(column, data);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IndexOutOfRangeException ||
                                       ex is OverflowException || ex is FormatException)
            {
                // e.g. a garbage day count that puts a date outside DateTime's range.
                return SqlValue.Unsupported("undecodable " + column.DataType.ToString().ToLowerInvariant() + " bytes");
            }
        }

        private static SqlValue DecodeCore(ColumnSchema column, ReadOnlySpan<byte> data)
        {
            switch (column.DataType)
            {
                case SqlDataType.Bit:
                    return DecodeBit((data[0] & 0x01) != 0);
                case SqlDataType.TinyInt:
                    return SqlValue.From((int)data[0], data[0].ToString(CultureInfo.InvariantCulture));
                case SqlDataType.SmallInt:
                {
                    short v = new SpanReader(data).ReadInt16();
                    return SqlValue.From(v, v.ToString(CultureInfo.InvariantCulture));
                }
                case SqlDataType.Int:
                {
                    int v = new SpanReader(data).ReadInt32();
                    return SqlValue.From(v, v.ToString(CultureInfo.InvariantCulture));
                }
                case SqlDataType.BigInt:
                {
                    long v = new SpanReader(data).ReadInt64();
                    return SqlValue.From(v, v.ToString(CultureInfo.InvariantCulture));
                }
                case SqlDataType.Real:
                {
                    float v = ReadSingleLE(data);
                    return SqlValue.From(v, v.ToString("R", CultureInfo.InvariantCulture));
                }
                case SqlDataType.Float:
                {
                    double v = ReadDoubleLE(data);
                    return SqlValue.From(v, v.ToString("R", CultureInfo.InvariantCulture));
                }
                case SqlDataType.SmallMoney:
                {
                    int raw = new SpanReader(data).ReadInt32();
                    decimal v = raw / 10000m;
                    return SqlValue.From(v, v.ToString(CultureInfo.InvariantCulture));
                }
                case SqlDataType.Money:
                {
                    // money is a plain little-endian signed 64-bit integer of ten-thousandths.
                    // (Verified against real SQL Server row images; the "swapped dwords"
                    // representation applies to in-memory conversions, not on-disk storage.)
                    long raw = new SpanReader(data).ReadInt64();
                    decimal v = raw / 10000m;
                    return SqlValue.From(v, v.ToString(CultureInfo.InvariantCulture));
                }
                case SqlDataType.Decimal:
                case SqlDataType.Numeric:
                    return DecodeDecimal(column, data);
                case SqlDataType.SmallDateTime:
                    return DecodeSmallDateTime(data);
                case SqlDataType.DateTime:
                    return DecodeDateTime(data);
                case SqlDataType.Date:
                    return DecodeDate(data);
                case SqlDataType.Time:
                    return DecodeTime(column.Scale, data);
                case SqlDataType.DateTime2:
                    return DecodeDateTime2(column.Scale, data);
                case SqlDataType.DateTimeOffset:
                    return DecodeDateTimeOffset(column.Scale, data);
                case SqlDataType.UniqueIdentifier:
                    return DecodeGuid(data);
                case SqlDataType.Char:
                case SqlDataType.VarChar:
                    return DecodeSingleByteString(data, trimTrailingSpaces: column.DataType == SqlDataType.Char);
                case SqlDataType.NChar:
                case SqlDataType.NVarChar:
                case SqlDataType.Xml:
                    return DecodeUnicodeString(data, trimTrailingSpaces: column.DataType == SqlDataType.NChar);
                case SqlDataType.Binary:
                case SqlDataType.VarBinary:
                    return DecodeBinary(data);
                case SqlDataType.Text:
                case SqlDataType.NText:
                case SqlDataType.Image:
                    return SqlValue.Unsupported("off-row LOB (not decoded in-log)");
                case SqlDataType.SqlVariant:
                    return SqlValue.Unsupported("sql_variant");
                default:
                    return SqlValue.Unsupported("unknown type");
            }
        }

        public static SqlValue DecodeBit(bool value) => SqlValue.From(value, value ? "1" : "0");

        private static SqlValue DecodeDecimal(ColumnSchema column, ReadOnlySpan<byte> data)
        {
            // Byte 0 is the sign (1 = positive, 0 = negative); the rest is a
            // little-endian unsigned integer mantissa scaled by 10^scale.
            bool positive = data[0] != 0;
            BigInteger mantissa = SpanReader.ReadLittleEndianUnsigned(data.Slice(1));
            if (!positive)
            {
                mantissa = -mantissa;
            }

            string text = FormatScaledInteger(mantissa, column.Scale);
            // Prefer a real decimal when it fits; otherwise keep full fidelity as
            // numeric text (rendered unquoted in T-SQL).
            if (TryToDecimal(mantissa, column.Scale, out decimal dec))
            {
                return SqlValue.From(dec, text);
            }

            return SqlValue.From(new SqlNumericText(text), text);
        }

        private static SqlValue DecodeSmallDateTime(ReadOnlySpan<byte> data)
        {
            // Like datetime, the time portion precedes the date portion (verified empirically):
            //   [0..2) ushort  minutes since midnight
            //   [2..4) ushort  days since 1900-01-01
            var r = new SpanReader(data);
            ushort minutes = r.ReadUInt16();
            ushort days = r.ReadUInt16();
            DateTime value = SqlEpoch1900.AddDays(days).AddMinutes(minutes);
            return SqlValue.From(value, value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
        }

        private static SqlValue DecodeDateTime(ReadOnlySpan<byte> data)
        {
            DateTime value = ReadSqlDateTime(data);
            return SqlValue.From(value, value.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// Reads an 8-byte SQL Server <c>datetime</c> value. The time portion precedes the
        /// date portion (verified empirically): <c>[0..4)</c> = 1/300-second clock ticks
        /// since midnight, <c>[4..8)</c> = signed day offset from 1900-01-01. Reused to
        /// decode transaction begin times out of LOP_BEGIN_XACT records.
        /// </summary>
        public static DateTime ReadSqlDateTime(ReadOnlySpan<byte> data)
        {
            var r = new SpanReader(data);
            uint ticks300 = r.ReadUInt32();
            int days = r.ReadInt32();
            long realTicks = (long)Math.Round(ticks300 * (TimeSpan.TicksPerSecond / 300.0));
            return SqlEpoch1900.AddDays(days).AddTicks(realTicks);
        }

        private static SqlValue DecodeDate(ReadOnlySpan<byte> data)
        {
            uint days = new SpanReader(data).ReadUInt24();
            DateTime value = SqlEpoch0001.AddDays(days);
            return SqlValue.From(value, value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        private static SqlValue DecodeTime(byte scale, ReadOnlySpan<byte> data)
        {
            TimeSpan value = ReadTimePortion(scale, data);
            return SqlValue.From(value, value.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture));
        }

        private static SqlValue DecodeDateTime2(byte scale, ReadOnlySpan<byte> data)
        {
            int timeLen = ColumnSchema.TemporalStorageLength(scale);
            TimeSpan time = ReadTimePortion(scale, data.Slice(0, timeLen));
            uint days = new SpanReader(data.Slice(timeLen, 3)).ReadUInt24();
            DateTime value = SqlEpoch0001.AddDays(days).Add(time);
            return SqlValue.From(value, value.ToString("yyyy-MM-dd HH:mm:ss.fffffff", CultureInfo.InvariantCulture));
        }

        private static SqlValue DecodeDateTimeOffset(byte scale, ReadOnlySpan<byte> data)
        {
            int timeLen = ColumnSchema.TemporalStorageLength(scale);
            TimeSpan time = ReadTimePortion(scale, data.Slice(0, timeLen));
            uint days = new SpanReader(data.Slice(timeLen, 3)).ReadUInt24();
            short offsetMinutes = new SpanReader(data.Slice(timeLen + 3, 2)).ReadInt16();
            // The stored datetime2 portion is UTC; the trailing int16 is the presented offset.
            DateTime utc = SqlEpoch0001.AddDays(days).Add(time);
            var value = new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToOffset(TimeSpan.FromMinutes(offsetMinutes));
            return SqlValue.From(value, value.ToString("yyyy-MM-dd HH:mm:ss.fffffff zzz", CultureInfo.InvariantCulture));
        }

        private static SqlValue DecodeGuid(ReadOnlySpan<byte> data)
        {
            // System.Guid's byte layout matches SQL Server's uniqueidentifier storage.
            var guid = new Guid(data.Slice(0, 16).ToArray());
            return SqlValue.From(guid, guid.ToString("D", CultureInfo.InvariantCulture));
        }

        /// <summary>
        /// The 32 code points where Windows-1252 differs from Latin-1 (bytes 0x80-0x9F,
        /// which Latin-1 leaves as control characters). Windows-1252 is the code page of
        /// the SQL_Latin1_General_CP1_* and Latin1_General_* collations — the default on
        /// virtually every Western SQL Server — so these bytes are real punctuation in
        /// char/varchar data: smart quotes, dashes, the euro sign. A value of 0 means the
        /// byte is genuinely undefined in Windows-1252.
        /// </summary>
        private static readonly char[] Cp1252HighRange =
        {
            '€', '\0',     '‚', 'ƒ', '„', '…', '†', '‡', // 80-87
            'ˆ', '‰', 'Š', '‹', 'Œ', '\0',     'Ž', '\0',     // 88-8F
            '\0',     '‘', '’', '“', '”', '•', '–', '—', // 90-97
            '˜', '™', 'š', '›', 'œ', '\0',     'ž', 'Ÿ', // 98-9F
        };

        private static SqlValue DecodeSingleByteString(ReadOnlySpan<byte> data, bool trimTrailingSpaces)
        {
            // Dependency-free single-byte decode. Bytes outside 0x80-0x9F map straight to
            // the same Unicode code point (true for both Latin-1 and Windows-1252); that
            // range is mapped through the table above. ASCII is always exact. Collations on
            // a different code page (Cyrillic, Greek, Shift-JIS, ...) remain a known
            // limitation documented in docs/LDF-FORMAT.md — the log records the bytes, not
            // the collation that gives them meaning.
            var sb = new StringBuilder(data.Length);
            for (int i = 0; i < data.Length; i++)
            {
                byte b = data[i];
                char mapped = b >= 0x80 && b <= 0x9F ? Cp1252HighRange[b - 0x80] : (char)b;
                sb.Append(mapped == '\0' && b != 0 ? (char)b : mapped);
            }

            string s = sb.ToString();
            if (trimTrailingSpaces) s = s.TrimEnd(' ');
            return SqlValue.From(s, s);
        }

        private static SqlValue DecodeUnicodeString(ReadOnlySpan<byte> data, bool trimTrailingSpaces)
        {
            string s = Encoding.Unicode.GetString(data.ToArray());
            if (trimTrailingSpaces) s = s.TrimEnd(' ');
            return SqlValue.From(s, s);
        }

        private static SqlValue DecodeBinary(ReadOnlySpan<byte> data)
        {
            byte[] bytes = data.ToArray();
            string hex = "0x" + BitConverter.ToString(bytes).Replace("-", string.Empty);
            return SqlValue.From(bytes, hex);
        }

        private static TimeSpan ReadTimePortion(byte scale, ReadOnlySpan<byte> data)
        {
            // time(scale) is an integer count of 10^-scale-second units since midnight.
            long units;
            switch (data.Length)
            {
                case 3: units = new SpanReader(data).ReadUInt24(); break;
                case 4: units = new SpanReader(data).ReadUInt32(); break;
                case 5:
                {
                    var r = new SpanReader(data);
                    ulong lo = r.ReadUInt32();
                    ulong hi = r.ReadByte();
                    units = (long)(lo | (hi << 32));
                    break;
                }
                default:
                    units = new SpanReader(data).ReadUInt24();
                    break;
            }

            long multiplier = Pow10(7 - scale); // convert 10^-scale seconds to 100-ns ticks
            return TimeSpan.FromTicks(units * multiplier);
        }

        private static float ReadSingleLE(ReadOnlySpan<byte> data)
        {
            byte[] b = data.Slice(0, 4).ToArray();
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return BitConverter.ToSingle(b, 0);
        }

        private static double ReadDoubleLE(ReadOnlySpan<byte> data)
        {
            byte[] b = data.Slice(0, 8).ToArray();
            if (!BitConverter.IsLittleEndian) Array.Reverse(b);
            return BitConverter.ToDouble(b, 0);
        }

        private static string FormatScaledInteger(BigInteger mantissa, int scale)
        {
            if (scale == 0) return mantissa.ToString(CultureInfo.InvariantCulture);

            bool negative = mantissa.Sign < 0;
            string digits = BigInteger.Abs(mantissa).ToString(CultureInfo.InvariantCulture);
            if (digits.Length <= scale)
            {
                digits = digits.PadLeft(scale + 1, '0');
            }

            string integerPart = digits.Substring(0, digits.Length - scale);
            string fractionPart = digits.Substring(digits.Length - scale);
            string result = integerPart + "." + fractionPart;
            return negative ? "-" + result : result;
        }

        private static bool TryToDecimal(BigInteger mantissa, int scale, out decimal value)
        {
            try
            {
                value = (decimal)mantissa;
                for (int i = 0; i < scale; i++) value /= 10m;
                return true;
            }
            catch (OverflowException)
            {
                value = default;
                return false;
            }
        }

        private static long Pow10(int exponent)
        {
            long result = 1;
            for (int i = 0; i < exponent; i++) result *= 10;
            return result;
        }
    }
}
