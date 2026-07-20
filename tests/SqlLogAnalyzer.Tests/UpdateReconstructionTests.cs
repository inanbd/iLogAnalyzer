using System;
using System.Collections.Generic;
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
    /// Covers UPDATE reconstruction: extracting LOP_MODIFY_ROW deltas from raw bytes, and
    /// replaying them onto a real row image to recover typed old/new values. The deltas and
    /// the base image are genuine SQL Server 2022 bytes.
    /// </summary>
    public class UpdateReconstructionTests
    {
        // Real LOP_MODIFY_ROW deltas captured from ShopDB (OrderId=1, page 0x150 slot 0):
        //   Qty (offset 16, smallint):  03 -> 05
        //   Total (offset 36, money):   EC4226 -> 1C9698   (250.75 -> 999.99)
        private static readonly PageSlot Loc = new PageSlot(1, 0x150, 0);

        private static byte[] BuildModifyRecord(int recordStart, PageSlot loc, int offsetInRow, byte[] oldBytes, byte[] newBytes)
        {
            int rounded = (oldBytes.Length + 3) & ~3;
            int size = recordStart + 76 + rounded + newBytes.Length + 8;
            var buf = new byte[size];
            buf[recordStart + 2] = 0x3E;                 // fixed-length marker
            buf[recordStart + 22] = 0x04;                // LOP_MODIFY_ROW
            buf[recordStart + 23] = 0x01;                // LCX_HEAP
            WriteU32(buf, recordStart + 4, 0x2A);        // LSN vlf
            WriteU32(buf, recordStart + 8, 0x1C8);       // LSN block
            WriteU32(buf, recordStart + 24, loc.PageNumber);
            WriteU16(buf, recordStart + 28, loc.FileId);
            WriteU16(buf, recordStart + 30, loc.Slot);
            WriteU16(buf, recordStart + 56, (ushort)offsetInRow);
            WriteU16(buf, recordStart + 58, (ushort)oldBytes.Length);
            Array.Copy(oldBytes, 0, buf, recordStart + 76, oldBytes.Length);
            Array.Copy(newBytes, 0, buf, recordStart + 76 + rounded, newBytes.Length);
            return buf;
        }

        private static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        private static void WriteU32(byte[] b, int o, uint v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }

        [Fact]
        public void ScanModifications_ExtractsOffsetLengthAndBytes()
        {
            byte[] rec = BuildModifyRecord(TransactionLogFile.HeaderPageSize, Loc, 36,
                Hex.Decode("EC4226"), Hex.Decode("1C9698"));

            RawRowModification mod = Assert.Single(new LogScanner(Array.Empty<TableSchema>()).ScanModifications(rec));

            Assert.Equal(Loc, mod.Location);
            Assert.Equal(36, mod.OffsetInRow);
            Assert.Equal(3, mod.Length);
            Assert.Equal("EC-42-26", BitConverter.ToString(mod.OldBytes));
            Assert.Equal("1C-96-98", BitConverter.ToString(mod.NewBytes));
        }

        private static RecoveredRow InsertedOrder1()
        {
            // OrderId=1 real insert image from the ShopDB fixture.
            var images = RealRowImages.Load("shop_row_images.txt", TestSchemas.Orders(), TestSchemas.Products());
            DataRecord rec = images.Inserted("sales.Orders", 1);
            // Rebuild the raw image bytes from the fixture line so we can overlay deltas.
            byte[] bytes = FindImageBytes("sales.Orders", 1);
            return new RecoveredRow(LogOperation.InsertRows, TestSchemas.Orders(), rec,
                LogSequenceNumber.AtBlock(0x2A, 0x1A8), 0, Loc, false, bytes);
        }

        private static byte[] FindImageBytes(string table, int id)
        {
            TableSchema schema = TestSchemas.Orders();
            string path = System.IO.Path.Combine(AppContext.BaseDirectory, "Fixtures", "shop_row_images.txt");
            foreach (string line in System.IO.File.ReadAllLines(path))
            {
                string[] parts = line.Split('|');
                if (parts.Length < 4 || !parts[0].Contains("INSERT") || !parts[1].StartsWith(schema.QualifiedName)) continue;
                byte[] bytes = Hex.Decode(parts[3]);
                if (DataRecordParser.Parse(bytes, schema)["OrderId"]!.Value.ClrValue is int oid && oid == id) return bytes;
            }

            throw new Xunit.Sdk.XunitException($"insert image for {table} {id} not found");
        }

        [Fact]
        public void Reconstruct_ReplaysDeltas_IntoTypedOldAndNewValues()
        {
            RecoveredRow insert = InsertedOrder1();
            var mods = new List<RawRowModification>
            {
                new RawRowModification(Loc, LogSequenceNumber.AtBlock(0x2A, 0x1C0), 16, Hex.Decode("03"), Hex.Decode("05"), 100),
                new RawRowModification(Loc, LogSequenceNumber.AtBlock(0x2A, 0x1C1), 36, Hex.Decode("EC4226"), Hex.Decode("1C9698"), 200),
            };

            var events = RowReconstructor.Reconstruct(TestSchemas.Orders(), new[] { insert }, mods);

            UpdateEvent qty = events.Single(e => e.Column.Name == "Qty");
            Assert.Equal("3", qty.OldValue.Display);
            Assert.Equal("5", qty.NewValue.Display);
            Assert.Equal("OrderId", qty.KeyColumn.Name);
            Assert.Equal(1, qty.KeyValue.ClrValue);

            UpdateEvent total = events.Single(e => e.Column.Name == "Total");
            Assert.Equal(250.75m, total.OldValue.ClrValue);
            Assert.Equal(999.99m, total.NewValue.ClrValue);
        }

        [Fact]
        public void Reconstruct_RejectsDelta_WhenOldBytesDoNotMatchImage()
        {
            RecoveredRow insert = InsertedOrder1();
            // Wrong "old" bytes for Qty (real is 03) -> the consistency gate must drop it.
            var mods = new List<RawRowModification>
            {
                new RawRowModification(Loc, LogSequenceNumber.AtBlock(0x2A, 0x1C0), 16, Hex.Decode("AB"), Hex.Decode("05"), 100),
            };

            Assert.Empty(RowReconstructor.Reconstruct(TestSchemas.Orders(), new[] { insert }, mods));
        }

        [Fact]
        public void RevertScript_GroupsByRow_AndKeysByIdentity()
        {
            RecoveredRow insert = InsertedOrder1();
            var mods = new List<RawRowModification>
            {
                new RawRowModification(Loc, LogSequenceNumber.AtBlock(0x2A, 0x1C0), 16, Hex.Decode("03"), Hex.Decode("05"), 100),
                new RawRowModification(Loc, LogSequenceNumber.AtBlock(0x2A, 0x1C1), 36, Hex.Decode("EC4226"), Hex.Decode("1C9698"), 200),
            };
            var events = RowReconstructor.Reconstruct(TestSchemas.Orders(), new[] { insert }, mods);

            string script = RecoveryScriptWriter.BuildRevertUpdatesScript(events);

            Assert.Contains("UPDATE [sales].[Orders] SET", script);
            Assert.Contains("[Qty] = 3", script);
            Assert.Contains("[Total] = 250.75", script);
            Assert.Contains("WHERE [OrderId] = 1", script);
        }
    }
}
