using System;
using System.Collections.Generic;
using System.IO;

namespace SqlLogAnalyzer.Core.Schema
{
    /// <summary>
    /// Loads table schemas from either a JSON descriptor or a <c>CREATE TABLE</c> SQL
    /// script, choosing by file extension and, when ambiguous, by content.
    /// </summary>
    public static class SchemaLoader
    {
        /// <summary>Loads schemas from a <c>.json</c> or <c>.sql</c> file.</summary>
        public static IReadOnlyList<TableSchema> LoadFile(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            string ext = Path.GetExtension(path);

            if (ext.Equals(".sql", StringComparison.OrdinalIgnoreCase))
            {
                return SqlDdlSchemaParser.ParseFile(path);
            }

            if (ext.Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                return SchemaJsonLoader.LoadFile(path);
            }

            // Unknown extension: sniff the content.
            return LoadText(File.ReadAllText(path));
        }

        /// <summary>Loads schemas from JSON or DDL text, detected by content.</summary>
        public static IReadOnlyList<TableSchema> LoadText(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));

            string trimmed = text.TrimStart();
            if (trimmed.StartsWith("{", StringComparison.Ordinal) || trimmed.StartsWith("[", StringComparison.Ordinal))
            {
                return SchemaJsonLoader.LoadText(text);
            }

            if (SqlDdlSchemaParser.LooksLikeDdl(text))
            {
                return SqlDdlSchemaParser.Parse(text);
            }

            throw new FormatException(
                "Could not detect schema format. Provide a JSON descriptor or a CREATE TABLE script.");
        }
    }
}
