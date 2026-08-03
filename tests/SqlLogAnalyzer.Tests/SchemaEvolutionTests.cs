using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Records;
using SqlLogAnalyzer.Core.Schema;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Dataset 3: recovering rows from a table whose schema changed mid-log.
    ///
    /// ALTER TABLE ADD/DROP COLUMN is metadata-only in SQL Server, so one table can leave
    /// row images in several different physical layouts, and a row deleted today may have
    /// been written under a layout the table no longer has. Every byte below is genuine
    /// SQL Server 2022 output captured from fn_dblog, and every expected value is SQL
    /// Server's own rendering of the row taken before it was deleted
    /// (tools/testdata/24_alter_expected_rows.sql).
    /// </summary>
    public class SchemaEvolutionTests
    {
        private static IReadOnlyList<TableSchema> Layouts() =>
            SqlDdlSchemaParser.Parse(AlterTableSchemas.MigrationDdl);

        // ---- Layout reconstruction ---------------------------------------------------

        [Fact]
        public void MigrationDdl_YieldsOnePhysicallyDistinctLayoutPerShape()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();

            // 6 DDL statements, but the two DROPs change no offset, no ordinal and no
            // column count, so they are indistinguishable from the original layout.
            Assert.Equal(4, layouts.Count);
            Assert.All(layouts, l => Assert.Equal("dbo.Orders", l.QualifiedName));
            Assert.Equal(new[] { 15, 16, 17, 18 }, layouts.Select(l => l.Columns.Count).ToArray());
        }

        [Fact]
        public void OriginalLayout_MatchesSqlServersPhysicalColumnCount()
        {
            TableSchema v1 = Layouts()[0];

            Assert.Equal(15, v1.Columns.Count);
            Assert.False(v1.HasDroppedColumns);
            // sys.system_internals_partition_columns put Region at leaf_offset 55 with
            // max_length 3, so the fixed region ends at 58.
            Assert.Equal(58, TableLayoutSelector.FixedRegionEnd(v1));
        }

        [Fact]
        public void CurrentLayout_KeepsDroppedColumnsAsReservedPlaceholders()
        {
            TableSchema current = Layouts()[3];

            // 16 live columns + the 2 dropped ones, whose slots SQL Server still reserves.
            Assert.Equal(18, current.Columns.Count);
            Assert.Equal(16, current.LiveColumns.Count());
            Assert.Equal(62, TableLayoutSelector.FixedRegionEnd(current));

            ColumnSchema weight = current.Columns.Single(c => c.Name == "Weight");
            ColumnSchema notes = current.Columns.Single(c => c.Name == "Notes");
            Assert.True(weight.IsDropped);
            Assert.True(notes.IsDropped);

            // The dropped fixed column keeps its position: everything after it must still
            // sit 4 bytes later than a naive "current definition" would put it.
            Assert.Equal(7, weight.Ordinal);
            Assert.Equal("OrderDate", current.Columns[8].Name);

            // The added columns went to the end, not into the hole Weight left behind.
            Assert.Equal(new[] { "Priority", "ShippedOn", "Comment" },
                current.Columns.Skip(15).Select(c => c.Name).ToArray());
        }

        [Fact]
        public void CurrentDefinitionAlone_CannotDescribeTheOriginalLayout()
        {
            TableSchema naive = SqlDdlSchemaParser.Parse(AlterTableSchemas.CurrentDefinitionOnlyDdl).Single();

            // The trap this dataset exists to demonstrate: dropping a 4-byte column and
            // adding 1+3 bytes of new ones leaves the fixed region exactly the same size,
            // so a size-only match accepts the old rows and misreads every column after
            // the drop. Only the column count gives it away.
            Assert.Equal(58, TableLayoutSelector.FixedRegionEnd(naive));
            Assert.Equal(58, TableLayoutSelector.FixedRegionEnd(Layouts()[0]));
            Assert.NotEqual(15, naive.Columns.Count);
        }

        // ---- Layout selection --------------------------------------------------------

        [Fact]
        public void EveryDeletedRowImage_SelectsTheLayoutItWasWrittenWith()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();
            var byLayout = new Dictionary<string, int>();

            foreach (AlterRowImages.Image image in AlterRowImages.Deleted())
            {
                TableSchema? layout = TableLayoutSelector.Select(layouts, image.Bytes, out bool uncertain);
                Assert.NotNull(layout);
                Assert.False(uncertain, $"row {image.OrderId} matched no layout exactly");

                string label = layout!.VersionLabel!;
                byLayout[label] = byLayout.TryGetValue(label, out int n) ? n + 1 : 1;
            }

            // 7 rows predate the ALTERs (5 deleted before them, plus rows 12 and 77 which
            // were deleted after but never rewritten); 4 carry the post-ALTER layout.
            Assert.Equal(2, byLayout.Count);
            Assert.Equal(7, byLayout.Values.Max());
            Assert.Equal(4, byLayout.Values.Min());
        }

        [Fact]
        public void CurrentDefinitionAlone_FlagsOldRowsAsUncertainRatherThanDecodingThemSilently()
        {
            var naive = new[] { SqlDdlSchemaParser.Parse(AlterTableSchemas.CurrentDefinitionOnlyDdl).Single() };

            foreach (AlterRowImages.Image image in AlterRowImages.Deleted().Where(i => i.IsOldLayout))
            {
                TableSchema? layout = TableLayoutSelector.Select(naive, image.Bytes, out bool uncertain);
                Assert.NotNull(layout);   // same fixed-region size, so it is still a candidate
                Assert.True(uncertain, $"row {image.OrderId} should be flagged, not trusted");
            }

            // ...and the post-ALTER rows are not even the right size for it.
            foreach (AlterRowImages.Image image in AlterRowImages.Deleted().Where(i => !i.IsOldLayout))
            {
                Assert.Null(TableLayoutSelector.Select(naive, image.Bytes, out _));
            }
        }

        // ---- Decoding: every deleted row, every column, against SQL Server's own values --

        [Fact]
        public void EveryDeletedRow_DecodesExactlyAsSqlServerHeldIt()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();
            IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> expected = AlterRowImages.ExpectedRows();

            Assert.Equal(11, expected.Count);
            int columnsChecked = 0;

            foreach (AlterRowImages.Image image in AlterRowImages.Deleted())
            {
                TableSchema layout = TableLayoutSelector.Select(layouts, image.Bytes, out _)!;
                DataRecord record = DataRecordParser.Parse(image.Bytes, layout);
                IReadOnlyDictionary<string, string> want = expected[image.OrderId];

                foreach (KeyValuePair<string, string> kv in want)
                {
                    DecodedColumn? actual = record.Columns.FirstOrDefault(
                        c => string.Equals(c.Name, kv.Key, StringComparison.OrdinalIgnoreCase));
                    Assert.True(actual != null, $"row {image.OrderId}: column {kv.Key} was not decoded");
                    AssertValueEquals(kv.Key, kv.Value, actual!, image.OrderId);
                    columnsChecked++;
                }
            }

            // 7 old-layout rows x 15 columns + 4 new-layout rows x 16 columns.
            Assert.Equal(169, columnsChecked);
        }

        [Fact]
        public void RowsDeletedAfterTheAlter_ButNeverRewritten_StillCarryTheOldLayoutAndItsData()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();

            // Rows 12 and 77 were deleted after the ALTERs. Nothing had rewritten them, so
            // their images are still 15-column originals — including the data of the two
            // columns the table no longer has.
            foreach (int orderId in new[] { 12, 77 })
            {
                AlterRowImages.Image image = AlterRowImages.Deleted().Single(i => i.OrderId == orderId);
                TableSchema layout = TableLayoutSelector.Select(layouts, image.Bytes, out _)!;

                Assert.Equal(15, layout.Columns.Count);
                Assert.False(layout.HasDroppedColumns); // in v1 these columns were still live

                DataRecord record = DataRecordParser.Parse(image.Bytes, layout);
                Assert.False(record["Weight"]!.Value.IsNull);
                Assert.NotNull(record["Notes"]);
            }
        }

        [Fact]
        public void RowRewrittenByAnUpdateAfterTheAlter_UsesTheNewLayout_AndKeepsDroppedColumnData()
        {
            // Row 33 was UPDATEd after the ALTERs, which materialised the added columns and
            // rewrote the record — but the storage engine left the dropped columns' bytes
            // untouched in their reserved slots, so the old data is still there.
            AlterRowImages.Image image = AlterRowImages.Deleted().Single(i => i.OrderId == 33);
            TableSchema layout = TableLayoutSelector.Select(Layouts(), image.Bytes, out _)!;
            DataRecord record = DataRecordParser.Parse(image.Bytes, layout);

            Assert.Equal(18, layout.Columns.Count);
            Assert.Equal(8, record["Priority"]!.Value.ClrValue);
            Assert.Equal("materialised", record["Comment"]!.Value.ClrValue);
            Assert.Equal("2024-07-01", record["ShippedOn"]!.Value.Display);

            // Survives in the reserved slot even though the column is gone from the table.
            Assert.Equal("Order note 33 — priorité normale ✔", record["Notes"]!.Value.ClrValue);
        }

        [Fact]
        public void RowsInsertedAfterTheAlter_ReportAddedColumns_AndNeverClaimDroppedOnesAreReal()
        {
            AlterRowImages.Image image = AlterRowImages.Deleted().Single(i => i.OrderId == 101);
            TableSchema layout = TableLayoutSelector.Select(Layouts(), image.Bytes, out _)!;
            DataRecord record = DataRecordParser.Parse(image.Bytes, layout);

            Assert.Equal(1, record["Priority"]!.Value.ClrValue);
            Assert.Equal("expedited", record["Comment"]!.Value.ClrValue);

            // The dropped columns are still decoded (their bytes exist) but are marked so a
            // caller never mistakes them for live data.
            Assert.True(layout.Columns.Single(c => c.Name == "Weight").IsDropped);
            Assert.True(layout.Columns.Single(c => c.Name == "Notes").IsDropped);
        }

        [Fact]
        public void ColumnsAddedAfterARowWasWritten_AreNotStoredRatherThanNull()
        {
            // Decode an original-layout row against the *current* layout. The three added
            // columns have no slot in it at all — reporting them as NULL would be a lie,
            // because SQL Server would serve Priority's DEFAULT of 5 for this row.
            AlterRowImages.Image image = AlterRowImages.Deleted().Single(i => i.OrderId == 7);
            TableSchema current = Layouts()[3];
            DataRecord record = DataRecordParser.Parse(image.Bytes, current);

            foreach (string column in new[] { "Priority", "ShippedOn", "Comment" })
            {
                Assert.True(record[column]!.Value.IsNotStored, $"{column} should be reported as not stored");
                Assert.False(record[column]!.Value.IsNull);
                Assert.Equal("DEFAULT", record[column]!.Value.ToSqlLiteral());
            }
        }

        // ---- Restore scripts ---------------------------------------------------------

        [Fact]
        public void RestoringAnOldLayoutRow_TargetsTheTableAsItIsToday()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();
            string sql = RecoveryScriptWriter.BuildRestoreDeletedScript(new[] { DeletedRow(7, layouts) }, layouts);

            // Weight and Notes hold real data in this row, but the table no longer has
            // them, so naming them would make the INSERT fail outright.
            Assert.DoesNotContain("[Weight]", sql);
            Assert.DoesNotContain("[Notes]", sql);

            // The data is not thrown away either — it is reported as unrestorable.
            Assert.Contains("dropped column data NOT restorable", sql);
            Assert.Contains("Weight=176.56", sql);

            // Columns added after this row was written are omitted so the table's DEFAULT
            // applies, which is the value SQL Server itself served for this row.
            Assert.DoesNotContain("[Priority]", sql);
            Assert.Contains("predates Priority, ShippedOn, Comment (DEFAULT applies)", sql);

            Assert.Contains("[OrderId], [CustomerId]", sql);
            Assert.Contains("layout v1 as created", sql);
        }

        [Fact]
        public void RestoringAPostAlterRow_NamesEveryCurrentColumn()
        {
            IReadOnlyList<TableSchema> layouts = Layouts();
            string sql = RecoveryScriptWriter.BuildRestoreDeletedScript(new[] { DeletedRow(101, layouts) }, layouts);

            Assert.Contains("[Priority]", sql);
            Assert.Contains("[ShippedOn]", sql);
            Assert.Contains("[Comment]", sql);
            Assert.DoesNotContain("[Weight]", sql);
            Assert.DoesNotContain("predates", sql);
        }

        private static RecoveredRow DeletedRow(int orderId, IReadOnlyList<TableSchema> layouts)
        {
            AlterRowImages.Image image = AlterRowImages.Deleted().Single(i => i.OrderId == orderId);
            TableSchema layout = TableLayoutSelector.Select(layouts, image.Bytes, out _)!;
            return new RecoveredRow(
                LogOperation.DeleteRows, layout, DataRecordParser.Parse(image.Bytes, layout),
                default, 0, default, false, image.Bytes);
        }

        // ---- Torn-write damage in the raw log ----------------------------------------

        /// <summary>
        /// The real image of row 77 as it sits in AlterTest_log.ldf at file offset 410044,
        /// where SQL Server's torn-write stamp fell on byte 68 of the record — inside the
        /// variable-column offset array. fn_dblog's copy of the same row (in the fixture)
        /// is intact, which is how we know exactly which byte the log itself overwrote.
        /// </summary>
        private const string TornRow77Image =
            "30003A004D00000011230130F02FB4350000000001C81B0100715D6B44DC3C0BF8004D00DC3C0B28DD2C79" +
            "55CE926456240B2FF0100BDE4C41540F00000003006000A4004000416476656E7475726520576F726B7320" +
            "4379636C6573202337374F00720064006500720020006E006F00740065002000370037002000142020007000" +
            "720069006F00720069007400E90020006E006F0072006D0061006C00650020001427534B552D31303230322D4C4154";

        [Fact]
        public void ATornWriteStampOnTheOffsetArray_IsDetected_NotSilentlyTrusted()
        {
            TableSchema layout = TableLayoutSelector.Select(Layouts(), Hex.Decode(TornRow77Image), out _)!;
            DataRecord damaged = DataRecordParser.Parse(Hex.Decode(TornRow77Image), layout);

            // The stamped byte shrank the stored length to 64 bytes — less than the record's
            // own structure requires, which is impossible in an intact record. Judging the
            // row by that length would have hidden the damage: it stops just short of the
            // sector boundary the stamp sits on.
            Assert.True(damaged.LengthIsInconsistent);
            Assert.True(damaged.ByteLength < damaged.StructuralEnd);
            Assert.Equal(damaged.StructuralEnd, damaged.Extent);

            // The intact copy of the same row must not trip the check.
            AlterRowImages.Image clean = AlterRowImages.Deleted().Single(i => i.OrderId == 77);
            DataRecord good = DataRecordParser.Parse(clean.Bytes, layout);
            Assert.False(good.LengthIsInconsistent);
            Assert.Equal(good.ByteLength, good.Extent);
            Assert.Equal("SKU-10202-LAT", good["Sku"]!.Value.ClrValue);
        }

        // ---- Comparison helpers ------------------------------------------------------

        /// <summary>
        /// Compares against SQL Server's own text rendering. Where the two render the same
        /// value differently (a float's exponent form, a GUID's case, trailing zeros on a
        /// datetime2) the comparison is made on the parsed value, not the text.
        /// </summary>
        private static void AssertValueEquals(string column, string want, DecodedColumn actual, int orderId)
        {
            string because = $"row {orderId}, column {column}";

            if (want == "(null)")
            {
                Assert.True(actual.Value.IsNull, $"{because}: expected NULL, got '{actual.Value.Display}'");
                return;
            }

            Assert.False(actual.Value.IsNull, $"{because}: expected '{want}', got NULL");

            switch (actual.Value.ClrValue)
            {
                case float f:
                    Assert.Equal(float.Parse(want, NumberStyles.Float, CultureInfo.InvariantCulture), f);
                    return;
                case double d:
                    Assert.Equal(double.Parse(want, NumberStyles.Float, CultureInfo.InvariantCulture), d);
                    return;
                case decimal dec:
                    Assert.Equal(decimal.Parse(want, NumberStyles.Float, CultureInfo.InvariantCulture), dec);
                    return;
                case Guid g:
                    Assert.Equal(Guid.Parse(want), g);
                    return;
                case DateTime dt:
                    Assert.Equal(DateTime.Parse(want, CultureInfo.InvariantCulture), dt);
                    return;
                case bool b:
                    Assert.Equal(want == "1", b);
                    return;
                default:
                    Assert.Equal(want, actual.Value.ClrValue?.ToString());
                    return;
            }
        }
    }

    /// <summary>
    /// Loads dataset 3's fixtures: the raw row images captured from fn_dblog, and the
    /// values SQL Server itself reported for those rows before they were deleted.
    /// </summary>
    internal static class AlterRowImages
    {
        internal sealed class Image
        {
            public Image(int orderId, byte[] bytes, bool isOldLayout)
            {
                OrderId = orderId;
                Bytes = bytes;
                IsOldLayout = isOldLayout;
            }

            public int OrderId { get; }
            public byte[] Bytes { get; }

            /// <summary>True when the image is in the 15-column layout that predates the ALTERs.</summary>
            public bool IsOldLayout { get; }
        }

        public static IReadOnlyList<Image> Deleted()
        {
            var images = new List<Image>();
            foreach (string line in ReadFixture("alter_row_images.txt"))
            {
                string[] parts = line.Split('|');
                if (parts.Length < 4 || parts[0].IndexOf("DELETE", StringComparison.OrdinalIgnoreCase) < 0) continue;

                byte[] bytes = Hex.Decode(parts[3]);
                int fixedEnd = bytes[2] | (bytes[3] << 8);
                int orderId = BitConverter.ToInt32(bytes, 4);
                images.Add(new Image(orderId, bytes, isOldLayout: fixedEnd == 58));
            }

            return images;
        }

        /// <summary>The deleted rows as SQL Server rendered them: OrderId -> column -> value.</summary>
        public static IReadOnlyDictionary<int, IReadOnlyDictionary<string, string>> ExpectedRows()
        {
            var rows = new Dictionary<int, IReadOnlyDictionary<string, string>>();
            foreach (string line in ReadFixture("alter_expected_rows.txt"))
            {
                // ROW|<layout>|<OrderId>|<column>=<value>|...
                string[] parts = line.Split('|');
                if (parts.Length < 4 || parts[0] != "ROW") continue;

                var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (string field in parts.Skip(3))
                {
                    int eq = field.IndexOf('=');
                    if (eq > 0) values[field.Substring(0, eq)] = field.Substring(eq + 1);
                }

                rows[int.Parse(parts[2], CultureInfo.InvariantCulture)] = values;
            }

            return rows;
        }

        private static IEnumerable<string> ReadFixture(string name)
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
            if (!File.Exists(path))
            {
                throw new FileNotFoundException(
                    $"Missing fixture '{name}'. Run tools/testdata/generate_alter.sh.", path);
            }

            return File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l));
        }
    }
}
