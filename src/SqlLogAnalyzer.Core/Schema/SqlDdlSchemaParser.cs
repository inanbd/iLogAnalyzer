using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Builds table schemas straight from <c>CREATE TABLE</c> DDL — the script most people
    /// already have. Columns keep their declared (physical) order, which is exactly what the
    /// record decoder needs. Handles bracketed/quoted and schema-qualified names, typed
    /// facets (<c>decimal(18,4)</c>, <c>nvarchar(50)</c>, <c>time(0)</c>, <c>varchar(max)</c>),
    /// <c>IDENTITY</c>, <c>NOT NULL</c>, line/block comments, batch separators, and skips
    /// table-level constraints. Non-CREATE-TABLE statements are ignored.
    /// </summary>
    public static class SqlDdlSchemaParser
    {
        private static readonly Regex CreateTableRx = new Regex(
            @"CREATE\s+TABLE\s+(?<name>(\[[^\]]+\]|""[^""]+""|\w+)(\s*\.\s*(\[[^\]]+\]|""[^""]+""|\w+))?)\s*\(",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        // Both the column name AND the type may be bracketed / double-quoted, e.g. SSMS
        // "Script Table as CREATE" emits `[Id] [int] IDENTITY(1,1) NOT NULL`.
        private static readonly Regex ColumnRx = new Regex(
            @"^\s*(\[(?<name>[^\]]+)\]|""(?<name>[^""]+)""|(?<name>\w+))\s+" +
            @"(\[(?<type>[^\]]+)\]|""(?<type>[^""]+)""|(?<type>\w+))" +
            @"\s*(\(\s*(?<args>[^)]*)\))?(?<rest>.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        private static readonly HashSet<string> ConstraintKeywords = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "CONSTRAINT", "PRIMARY", "FOREIGN", "UNIQUE", "CHECK", "KEY", "INDEX", "PERIOD"
        };

        public static IReadOnlyList<TableSchema> ParseFile(string path) => Parse(File.ReadAllText(path));

        public static IReadOnlyList<TableSchema> Parse(string sql)
        {
            if (sql == null) throw new ArgumentNullException(nameof(sql));
            string clean = StripComments(sql);
            var tables = new List<TableSchema>();

            foreach (Match m in CreateTableRx.Matches(clean))
            {
                int openParen = m.Index + m.Length - 1;
                int closeParen = MatchingParen(clean, openParen);
                if (closeParen < 0) continue;

                string body = clean.Substring(openParen + 1, closeParen - openParen - 1);
                (string schema, string name) = SplitQualifiedName(m.Groups["name"].Value);

                TableSchema.Builder builder = TableSchema.Create(name, schema);
                int columnCount = 0;
                foreach (string part in SplitTopLevel(body))
                {
                    if (TryAddColumn(builder, part)) columnCount++;
                }

                if (columnCount > 0) tables.Add(builder.Build());
            }

            return tables;
        }

        private static bool TryAddColumn(TableSchema.Builder builder, string columnDef)
        {
            string trimmed = columnDef.Trim();
            if (trimmed.Length == 0) return false;

            // Skip table-level constraints (their first word is a constraint keyword, and
            // it is not bracketed like a column name would need to be to reuse the word).
            string firstWord = FirstWord(trimmed);
            if (!trimmed.StartsWith("[", StringComparison.Ordinal) &&
                !trimmed.StartsWith("\"", StringComparison.Ordinal) &&
                ConstraintKeywords.Contains(firstWord))
            {
                return false;
            }

            Match m = ColumnRx.Match(trimmed);
            if (!m.Success) return false;

            string name = m.Groups["name"].Value;
            string type = m.Groups["type"].Value;

            // Computed column (`Col AS <expr>`): not stored (unless PERSISTED), so it does
            // not occupy a slot in the row image — skip it rather than fail on "AS".
            if (type.Equals("AS", System.StringComparison.OrdinalIgnoreCase)) return false;
            string args = m.Groups["args"].Success ? m.Groups["args"].Value : string.Empty;
            string rest = m.Groups["rest"].Value;

            bool nullable = !Regex.IsMatch(rest, @"\bNOT\s+NULL\b", RegexOptions.IgnoreCase);
            bool identity = Regex.IsMatch(rest, @"\bIDENTITY\b", RegexOptions.IgnoreCase);

            (int length, int precision, int scale) = ParseTypeArgs(type, args);
            SchemaColumnFactory.Add(builder, name, type, nullable, length, precision, scale, identity);
            return true;
        }

        private static (int length, int precision, int scale) ParseTypeArgs(string type, string args)
        {
            int length = 0, precision = -1, scale = -1;
            if (args.Length == 0) return (length, precision, scale);

            string[] parts = args.Split(',');
            string a0 = parts[0].Trim();

            switch (type.Trim().ToLowerInvariant())
            {
                case "decimal":
                case "numeric":
                    precision = ParseIntOrDefault(a0, -1);
                    if (parts.Length > 1) scale = ParseIntOrDefault(parts[1], 0);
                    break;
                case "time":
                case "datetime2":
                case "datetimeoffset":
                    scale = ParseIntOrDefault(a0, -1);
                    break;
                case "char":
                case "varchar":
                case "nchar":
                case "nvarchar":
                case "binary":
                case "varbinary":
                    length = a0.Equals("max", StringComparison.OrdinalIgnoreCase) ? -1 : ParseIntOrDefault(a0, 0);
                    break;
            }

            return (length, precision, scale);
        }

        private static int ParseIntOrDefault(string s, int fallback) =>
            int.TryParse(s.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;

        /// <summary>Splits a comma-separated list, ignoring commas nested inside parentheses.</summary>
        private static IEnumerable<string> SplitTopLevel(string body)
        {
            int depth = 0, start = 0;
            for (int i = 0; i < body.Length; i++)
            {
                char c = body[i];
                if (c == '(') depth++;
                else if (c == ')') depth--;
                else if (c == ',' && depth == 0)
                {
                    yield return body.Substring(start, i - start);
                    start = i + 1;
                }
            }

            if (start < body.Length) yield return body.Substring(start);
        }

        private static int MatchingParen(string text, int openIndex)
        {
            int depth = 0;
            for (int i = openIndex; i < text.Length; i++)
            {
                if (text[i] == '(') depth++;
                else if (text[i] == ')' && --depth == 0) return i;
            }

            return -1;
        }

        private static (string schema, string name) SplitQualifiedName(string qualified)
        {
            string[] parts = qualified.Split('.');
            if (parts.Length >= 2)
            {
                return (Unquote(parts[parts.Length - 2]), Unquote(parts[parts.Length - 1]));
            }

            return ("dbo", Unquote(parts[0]));
        }

        private static string Unquote(string identifier)
        {
            string s = identifier.Trim();
            if (s.Length >= 2 && (s[0] == '[' && s[s.Length - 1] == ']')) return s.Substring(1, s.Length - 2);
            if (s.Length >= 2 && (s[0] == '"' && s[s.Length - 1] == '"')) return s.Substring(1, s.Length - 2);
            return s;
        }

        private static string FirstWord(string s)
        {
            int i = 0;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '(') i++;
            return s.Substring(0, i);
        }

        private static string StripComments(string sql)
        {
            // Remove /* ... */ block comments and -- line comments.
            string noBlock = Regex.Replace(sql, @"/\*.*?\*/", " ", RegexOptions.Singleline);
            return Regex.Replace(noBlock, @"--[^\n]*", " ");
        }

        /// <summary>Quick check: does this text look like CREATE TABLE DDL?</summary>
        public static bool LooksLikeDdl(string text) =>
            CreateTableRx.IsMatch(StripComments(text));
    }
}
