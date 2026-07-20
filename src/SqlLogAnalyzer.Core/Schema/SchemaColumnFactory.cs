using System;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Maps a SQL type name + facets to a column on a <see cref="TableSchema.Builder"/>.
    /// Shared by every schema source (JSON, CREATE TABLE DDL) so they interpret types
    /// identically. <paramref name="precision"/> / <paramref name="scale"/> use -1 to mean
    /// "unspecified", so an explicit 0 (e.g. <c>time(0)</c>) is honored.
    /// </summary>
    public static class SchemaColumnFactory
    {
        public static void Add(
            TableSchema.Builder b,
            string name,
            string type,
            bool nullable,
            int length,
            int precision,
            int scale,
            bool identity)
        {
            byte DecimalPrecision() => precision < 0 ? (byte)18 : (byte)precision;
            byte DecimalScale() => scale < 0 ? (byte)0 : (byte)scale;
            byte TemporalScale() => scale < 0 ? (byte)7 : (byte)scale;

            switch (type.Trim().ToLowerInvariant())
            {
                case "bit": b.Bit(name, nullable); break;
                case "tinyint": b.TinyInt(name, nullable, identity); break;
                case "smallint": b.SmallInt(name, nullable, identity); break;
                case "int": b.Int(name, nullable, identity); break;
                case "bigint": b.BigInt(name, nullable, identity); break;
                case "real": b.Real(name, nullable); break;
                case "float": b.Float(name, nullable); break;
                case "money": b.Money(name, nullable); break;
                case "smallmoney": b.SmallMoney(name, nullable); break;
                case "decimal":
                case "numeric": b.Decimal(name, DecimalPrecision(), DecimalScale(), nullable, identity); break;
                case "date": b.Date(name, nullable); break;
                case "time": b.Time(name, TemporalScale(), nullable); break;
                case "smalldatetime": b.SmallDateTime(name, nullable); break;
                case "datetime": b.DateTime(name, nullable); break;
                case "datetime2": b.DateTime2(name, TemporalScale(), nullable); break;
                case "datetimeoffset": b.DateTimeOffset(name, TemporalScale(), nullable); break;
                case "char": b.Char(name, length, nullable); break;
                case "varchar": b.VarChar(name, length, nullable); break;
                case "nchar": b.NChar(name, length, nullable); break;
                case "nvarchar": b.NVarChar(name, length, nullable); break;
                case "binary": b.Binary(name, length, nullable); break;
                case "varbinary": b.VarBinary(name, length, nullable); break;
                case "uniqueidentifier":
                case "guid": b.UniqueIdentifier(name, nullable); break;
                default:
                    throw new FormatException($"Unsupported column type '{type}' for column '{name}'.");
            }
        }
    }
}
