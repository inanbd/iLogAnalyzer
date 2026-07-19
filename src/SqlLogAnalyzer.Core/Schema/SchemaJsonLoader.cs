using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Loads table schemas from a small JSON document so the analyzer can be pointed at
    /// any table without recompiling. Example:
    /// <code>
    /// {
    ///   "tables": [
    ///     {
    ///       "name": "Employees", "schema": "dbo",
    ///       "columns": [
    ///         { "name": "Id",       "type": "int",     "nullable": false },
    ///         { "name": "Salary",   "type": "money" },
    ///         { "name": "Balance",  "type": "decimal", "precision": 18, "scale": 4 },
    ///         { "name": "Name",     "type": "nvarchar","length": 50 }
    ///       ]
    ///     }
    ///   ]
    /// }
    /// </code>
    /// <para><c>length</c> is the declared character/byte length exactly as in the DDL
    /// (e.g. <c>nvarchar(50)</c> =&gt; 50). Columns must be listed in table (creation) order.</para>
    /// </summary>
    public static class SchemaJsonLoader
    {
        public static IReadOnlyList<TableSchema> LoadFile(string path)
        {
            using FileStream stream = File.OpenRead(path);
            return Load(stream);
        }

        public static IReadOnlyList<TableSchema> LoadText(string json)
        {
            using var doc = JsonDocument.Parse(json);
            return Parse(doc.RootElement);
        }

        public static IReadOnlyList<TableSchema> Load(Stream stream)
        {
            using var doc = JsonDocument.Parse(stream);
            return Parse(doc.RootElement);
        }

        private static IReadOnlyList<TableSchema> Parse(JsonElement root)
        {
            var tables = new List<TableSchema>();
            if (!root.TryGetProperty("tables", out JsonElement tablesElement))
            {
                throw new FormatException("Schema JSON must have a top-level 'tables' array.");
            }

            foreach (JsonElement tableEl in tablesElement.EnumerateArray())
            {
                string name = GetString(tableEl, "name") ?? throw new FormatException("A table is missing 'name'.");
                string schema = GetString(tableEl, "schema") ?? "dbo";

                TableSchema.Builder builder = TableSchema.Create(name, schema);
                foreach (JsonElement col in tableEl.GetProperty("columns").EnumerateArray())
                {
                    string colName = GetString(col, "name") ?? throw new FormatException($"A column in '{name}' is missing 'name'.");
                    string typeName = GetString(col, "type") ?? throw new FormatException($"Column '{colName}' is missing 'type'.");
                    bool nullable = !col.TryGetProperty("nullable", out JsonElement nEl) || nEl.GetBoolean();
                    bool identity = col.TryGetProperty("identity", out JsonElement idEl) && idEl.GetBoolean();
                    int length = GetInt(col, "length", 0);
                    // -1 = "not specified", so an explicit 0 (e.g. time(0)) survives.
                    int precision = GetInt(col, "precision", -1);
                    int scale = GetInt(col, "scale", -1);

                    AddColumn(builder, colName, typeName, nullable, length, precision, scale, identity);
                }

                tables.Add(builder.Build());
            }

            return tables;
        }

        private static void AddColumn(TableSchema.Builder b, string name, string type, bool nullable, int length, int precision, int scale, bool identity)
        {
            // precision / scale arrive as -1 when absent from the JSON so that explicit
            // zeros (time(0), datetime2(0)) are honored instead of falling to defaults.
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

        private static string? GetString(JsonElement el, string prop) =>
            el.TryGetProperty(prop, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static int GetInt(JsonElement el, string prop, int fallback) =>
            el.TryGetProperty(prop, out JsonElement v) && v.TryGetInt32(out int i) ? i : fallback;
    }
}
