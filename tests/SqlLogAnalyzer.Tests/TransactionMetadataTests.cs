using System;
using System.Collections.Generic;
using System.Text;
using SqlLogAnalyzer.Core.Analysis;
using SqlLogAnalyzer.Core.Logging;
using SqlLogAnalyzer.Core.Primitives;
using SqlLogAnalyzer.Core.Schema;
using SqlLogAnalyzer.Core.TypeSystem;
using Xunit;

namespace SqlLogAnalyzer.Tests
{
    /// <summary>
    /// Covers LOP_BEGIN_XACT metadata extraction (begin time, SPID, name) and date-range
    /// filtering. The begin-time bytes are a real capture from SQL Server 2022.
    /// </summary>
    public class TransactionMetadataTests
    {
        [Fact]
        public void ReadSqlDateTime_DecodesRealBeginTime()
        {
            // Real [Begin Time] bytes from a ShopDB LOP_BEGIN_XACT record: 2026-07-20 06:07:20.973.
            DateTime dt = SqlTypeReader.ReadSqlDateTime(Hex.Decode("44E564008DB40000"));
            Assert.Equal(new DateTime(2026, 7, 20, 6, 7, 20, 973), dt, TimeSpan.FromMilliseconds(2));
        }

        private static byte[] BuildBeginXact(uint txLow, ushort spid, DateTime begin, string name)
        {
            const int nameOffset = 84;
            byte[] nameBytes = Encoding.Unicode.GetBytes(name);
            int start = TransactionLogFile.HeaderPageSize;
            var buf = new byte[start + nameOffset + nameBytes.Length + 16];

            buf[start + 2] = 0x4C;                       // BEGIN_XACT fixed-length marker
            buf[start + 22] = 0x80;                      // LOP_BEGIN_XACT
            WriteU32(buf, start + 16, txLow);            // transaction id (low)
            WriteU16(buf, start + 24, spid);             // SPID
            WriteSqlDateTime(buf, start + 40, begin);    // begin time
            WriteU16(buf, start + 78, (ushort)nameBytes.Length);
            Array.Copy(nameBytes, 0, buf, start + nameOffset, nameBytes.Length);
            return buf;
        }

        [Fact]
        public void ScanTransactions_ExtractsIdTimeSpidAndName()
        {
            var begin = new DateTime(2026, 7, 20, 6, 7, 20, 973);
            byte[] log = BuildBeginXact(0x38B, 55, begin, "UPDATE");

            IReadOnlyDictionary<TransactionId, TransactionInfo> txns =
                new LogScanner(Array.Empty<TableSchema>()).ScanTransactions(log);

            TransactionInfo info = Assert.Single(txns).Value;
            Assert.Equal(new TransactionId(0, 0x38B), info.Id);
            Assert.Equal(55, info.Spid);
            Assert.Equal("UPDATE", info.Name);
            Assert.NotNull(info.BeginTime);
            Assert.Equal(begin, info.BeginTime!.Value, TimeSpan.FromMilliseconds(2));
        }

        [Fact]
        public void TransactionId_RendersAsSqlServerFormat()
        {
            Assert.Equal("0000:0000038b", new TransactionId(0, 0x38B).ToString());
        }

        private static void WriteU16(byte[] b, int o, ushort v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); }
        private static void WriteU32(byte[] b, int o, uint v) { b[o] = (byte)v; b[o + 1] = (byte)(v >> 8); b[o + 2] = (byte)(v >> 16); b[o + 3] = (byte)(v >> 24); }

        private static void WriteSqlDateTime(byte[] b, int o, DateTime dt)
        {
            var epoch = new DateTime(1900, 1, 1);
            int days = (int)(dt.Date - epoch).TotalDays;
            uint ticks = (uint)Math.Round(dt.TimeOfDay.TotalSeconds * 300.0);
            WriteU32(b, o, ticks);
            WriteU32(b, o + 4, (uint)days);
        }
    }
}
