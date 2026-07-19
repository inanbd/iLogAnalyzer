using System;
using System.Collections.Generic;
using System.IO;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Loads the committed fixture of real SQL Server row images (captured from
    /// fn_dblog's [RowLog Contents 0]) and decodes each one with the matching schema.
    /// The fixture makes the decoder tests self-contained: they exercise genuine
    /// SQL Server bytes without needing a live server or the raw .ldf file.
    /// </summary>
    internal sealed class RealRowImages
    {
        private readonly Dictionary<string, DataRecord> _byKey = new(StringComparer.OrdinalIgnoreCase);

        private RealRowImages() { }

        public static RealRowImages Load()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "real_row_images.txt");
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    "Missing fixture. Run tools/testdata/generate.sh to regenerate real row images.", path);
            }

            var images = new RealRowImages();
            TableSchema employees = TestSchemas.Employees();
            TableSchema typeSamples = TestSchemas.TypeSamples();

            foreach (string line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Split('|');
                if (parts.Length < 4) continue;

                string operation = parts[0];
                string table = parts[1];
                TableSchema schema = table.EndsWith("Employees", StringComparison.OrdinalIgnoreCase)
                    ? employees
                    : typeSamples;

                byte[] image = Hex.Decode(parts[3]);
                DataRecord record = DataRecordParser.Parse(image, schema);
                int id = Convert.ToInt32(record["Id"]!.Value.ClrValue);

                bool isDelete = operation.IndexOf("DELETE", StringComparison.OrdinalIgnoreCase) >= 0;
                images._byKey[Key(schema.Name, isDelete, id)] = record;
            }

            return images;
        }

        /// <summary>An inserted row image for the given table and Id.</summary>
        public DataRecord Inserted(string tableName, int id) => Get(Key(tableName, false, id));

        /// <summary>A deleted row image (LOP_DELETE_ROWS) for the given table and Id.</summary>
        public DataRecord Deleted(string tableName, int id) => Get(Key(tableName, true, id));

        private DataRecord Get(string key)
        {
            if (_byKey.TryGetValue(key, out DataRecord? record)) return record;
            throw new KeyNotFoundException($"No captured row image for '{key}'.");
        }

        private static string Key(string table, bool isDelete, int id) => $"{table}#{(isDelete ? "DEL" : "INS")}#{id}";
    }
}
