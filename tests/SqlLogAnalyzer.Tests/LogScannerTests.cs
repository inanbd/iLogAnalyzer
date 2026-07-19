using System;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Schema;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Exercises the raw-log scanner over a synthetic buffer: an 8 KB header page, a
    /// minimal-but-valid DML log-record header, and a real captured row image. This keeps
    /// the scanner's framing logic under test without needing the multi-megabyte .ldf.
    /// </summary>
    public class LogScannerTests
    {
        // Bob's (Id=2) real LOP_DELETE_ROWS row image, 87 bytes.
        private const string BobImageHex =
            "3000400002000000002DCEFF487C7804000000000101000000000000007A008BFCFA210940BA3F0B" +
            "80B6E6005FAA0000222222222222222222222222222222220D00001002004D005700426F62420072" +
            "006F0077006E00";

        private static byte[] BuildSyntheticLog(byte operation, out int imageOffset)
        {
            byte[] image = Hex.Decode(BobImageHex);
            const int headerPage = TransactionLogFile.HeaderPageSize;
            const int recordHeaderLen = 68;

            var buffer = new byte[headerPage + recordHeaderLen + image.Length + 16];
            int recordStart = headerPage;

            // Minimal DML log-record header the scanner recognises.
            buffer[recordStart + 2] = 0x3E;            // fixed-length marker (0x003E)
            buffer[recordStart + 3] = 0x00;
            WriteUInt32(buffer, recordStart + 4, 0x2A);      // current LSN: VLF sequence
            WriteUInt32(buffer, recordStart + 8, 0x1C0);     // current LSN: block number
            buffer[recordStart + 12] = 0x07;                 // current LSN: slot
            buffer[recordStart + 22] = operation;            // operation code
            buffer[recordStart + 23] = 0x01;                 // context (LCX_HEAP)

            imageOffset = recordStart + recordHeaderLen;
            Array.Copy(image, 0, buffer, imageOffset, image.Length);
            return buffer;
        }

        private static void WriteUInt32(byte[] b, int o, uint v)
        {
            b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24);
        }

        [Fact]
        public void Scanner_FindsAndClassifies_DeletedRow()
        {
            byte[] log = BuildSyntheticLog((byte)LogOperation.DeleteRows, out int imageOffset);
            var scanner = new LogScanner(new[] { TestSchemas.Employees() });

            var results = scanner.Scan(log);

            RecoveredRow row = Assert.Single(results);
            Assert.Equal(LogOperation.DeleteRows, row.Operation);
            Assert.Equal("DELETE", row.Verb);
            Assert.Equal(imageOffset, row.FileOffset);
            Assert.Equal("dbo.Employees", row.Table.QualifiedName);
            Assert.Equal(2, row.Row["Id"]!.Value.ClrValue);
            Assert.Equal("Bob", row.Row["FirstName"]!.Value.ClrValue);
            Assert.Equal(new LogSequenceNumber(0x2A, 0x1C0, 0x07), row.Lsn);
            Assert.False(row.SpansSectorBoundary);
        }

        [Fact]
        public void Scanner_ClassifiesInsert_AndRespectsFilter()
        {
            byte[] log = BuildSyntheticLog((byte)LogOperation.InsertRows, out _);
            var scanner = new LogScanner(new[] { TestSchemas.Employees() });

            Assert.Equal(LogOperation.InsertRows, Assert.Single(scanner.Scan(log)).Operation);

            // Filtering out inserts should yield nothing.
            var deletesOnly = scanner.Scan(log, new ScanOptions { IncludeInserts = false });
            Assert.Empty(deletesOnly);
        }

        [Fact]
        public void Scanner_GeneratesRestoreScript_ForDeletedRow()
        {
            byte[] log = BuildSyntheticLog((byte)LogOperation.DeleteRows, out _);
            var results = new LogScanner(new[] { TestSchemas.Employees() }).Scan(log);

            string script = RecoveryScriptWriter.BuildRestoreDeletedScript(results);

            Assert.Contains("INSERT INTO [dbo].[Employees]", script);
            Assert.Contains("N'Bob'", script);
            Assert.Contains("SET IDENTITY_INSERT [dbo].[Employees] ON;", script);
        }
    }
}
