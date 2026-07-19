using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Loads a committed fixture of real SQL Server row images (captured from fn_dblog's
    /// [RowLog Contents 0]) and decodes each one with the matching schema. The fixtures
    /// make the decoder tests self-contained: they exercise genuine SQL Server bytes
    /// without needing a live server or the raw .ldf file.
    /// </summary>
    internal sealed class RealRowImages
    {
        private readonly Dictionary<string, DataRecord> _byKey = new(StringComparer.OrdinalIgnoreCase);

        private RealRowImages() { }

        /// <summary>
        /// Loads <paramref name="fixtureFile"/> from the test Fixtures folder, decoding each
        /// row image with whichever of <paramref name="schemas"/> matches its AllocUnitName.
        /// </summary>
        public static RealRowImages Load(string fixtureFile, params TableSchema[] schemas)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", fixtureFile);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"Missing fixture '{fixtureFile}'. Run the matching tools/testdata generator.", path);
            }

            var images = new RealRowImages();
            foreach (string line in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                string[] parts = line.Split('|');
                if (parts.Length < 4) continue;

                string operation = parts[0];
                string allocUnit = parts[1];
                TableSchema? schema = schemas.FirstOrDefault(s =>
                    allocUnit.StartsWith(s.QualifiedName, StringComparison.OrdinalIgnoreCase));
                if (schema is null) continue;

                byte[] image = Hex.Decode(parts[3]);
                DataRecord record = DataRecordParser.Parse(image, schema);
                int id = Convert.ToInt32(record.Columns[0].Value.ClrValue);

                bool isDelete = operation.IndexOf("DELETE", StringComparison.OrdinalIgnoreCase) >= 0;
                images._byKey[Key(schema.QualifiedName, isDelete, id)] = record;
            }

            return images;
        }

        public DataRecord Inserted(string qualifiedTable, int id) => Get(Key(qualifiedTable, false, id));
        public DataRecord Deleted(string qualifiedTable, int id) => Get(Key(qualifiedTable, true, id));

        private DataRecord Get(string key)
        {
            if (_byKey.TryGetValue(key, out DataRecord? record)) return record;
            throw new KeyNotFoundException($"No captured row image for '{key}'.");
        }

        private static string Key(string table, bool isDelete, int id) => $"{table}#{(isDelete ? "DEL" : "INS")}#{id}";
    }
}
