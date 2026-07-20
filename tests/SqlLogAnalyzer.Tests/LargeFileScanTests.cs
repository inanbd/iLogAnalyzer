using System;
using System.IO;
using System.Linq;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Primitives;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Proves the windowed, streamed file scan (which is what lets the tool handle logs far
    /// larger than 2 GB) returns exactly the same records as scanning the whole buffer in
    /// memory — every record found once, none missed or duplicated across window boundaries.
    /// Tiny window sizes force boundaries to fall inside record headers and images.
    /// </summary>
    public class LargeFileScanTests
    {
        // Bob's real 87-byte Employees row image; the Id (int at offset 4) is patched per record.
        private const string BobImageHex =
            "3000400002000000002DCEFF487C7804000000000101000000000000007A008BFCFA210940BA3F0B" +
            "80B6E6005FAA0000222222222222222222222222222222220D00001002004D005700426F62420072" +
            "006F0077006E00";

        private static byte[] BuildMultiRecordLog(int recordCount)
        {
            byte[] image = Hex.Decode(BobImageHex);
            const int header = 68;      // DELETE/INSERT header length before the image
            const int slot = 260;       // per-record spacing (record + padding)
            int total = TransactionLogFile.HeaderPageSize + recordCount * slot + 4096;
            var buffer = new byte[total];

            for (int i = 0; i < recordCount; i++)
            {
                int recStart = TransactionLogFile.HeaderPageSize + i * slot;
                buffer[recStart + 2] = 0x3E;   // fixed-length marker
                buffer[recStart + 22] = 0x02;  // LOP_INSERT_ROWS
                buffer[recStart + 23] = 0x01;  // LCX_HEAP
                int img = recStart + header;
                Array.Copy(image, 0, buffer, img, image.Length);
                // Give each record a distinct Id so we can assert the exact set found.
                buffer[img + 4] = (byte)i;
                buffer[img + 5] = (byte)(i >> 8);
                buffer[img + 6] = 0;
                buffer[img + 7] = 0;
            }

            return buffer;
        }

        [Theory]
        [InlineData(61)]     // window smaller than a record header
        [InlineData(149)]    // odd size, boundaries land mid-image
        [InlineData(512)]    // a sector
        [InlineData(4096)]   // a page
        public void WindowedFileScan_MatchesInMemoryScan(int windowStep)
        {
            const int recordCount = 40;
            byte[] log = BuildMultiRecordLog(recordCount);

            int[] inMemoryIds = new LogScanner(new[] { TestSchemas.Employees() })
                .Scan(log)
                .Select(r => (int)r.Row["Id"]!.Value.ClrValue!)
                .OrderBy(x => x)
                .ToArray();
            Assert.Equal(Enumerable.Range(0, recordCount), inMemoryIds); // sanity: all present in-memory

            string path = Path.Combine(Path.GetTempPath(), $"sla_window_{Guid.NewGuid():N}.ldf");
            try
            {
                File.WriteAllBytes(path, log);
                var scanner = new LogScanner(new[] { TestSchemas.Employees() });
                scanner.SetWindowForTesting(windowStep, 64 * 1024);

                RawScanResult result = scanner.ScanAll(TransactionLogFile.Open(path));
                int[] windowedIds = result.Rows
                    .Select(r => (int)r.Row["Id"]!.Value.ClrValue!)
                    .OrderBy(x => x)
                    .ToArray();

                // Same set, same count -> found once each, across ~hundreds of window boundaries.
                Assert.Equal(inMemoryIds, windowedIds);
                Assert.Equal(recordCount, result.Rows.Count);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void FileOffsets_AreAbsolute_AcrossWindows()
        {
            byte[] log = BuildMultiRecordLog(10);
            string path = Path.Combine(Path.GetTempPath(), $"sla_offsets_{Guid.NewGuid():N}.ldf");
            try
            {
                File.WriteAllBytes(path, log);
                var scanner = new LogScanner(new[] { TestSchemas.Employees() });
                scanner.SetWindowForTesting(97, 64 * 1024);
                RawScanResult result = scanner.ScanAll(TransactionLogFile.Open(path));

                // Absolute file offsets must be strictly increasing and within the file.
                long[] offsets = result.Rows.Select(r => r.FileOffset).ToArray();
                Assert.Equal(offsets.OrderBy(x => x).ToArray(), offsets);
                Assert.All(offsets, o => Assert.InRange(o, TransactionLogFile.HeaderPageSize, log.Length));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
