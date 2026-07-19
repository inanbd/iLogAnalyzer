using System;
using System.Collections.Generic;
using System.IO;
using SqlLogAnalyzer.Core.Primitives;

namespace SqlLogAnalyzer.Core.Logging
{
    /// <summary>A log block (a run of 512-byte sectors) located within a transaction log file.</summary>
    public sealed class LogBlock
    {
        public LogBlock(long fileOffset, uint virtualLogFileSequence, uint blockNumber)
        {
            FileOffset = fileOffset;
            VirtualLogFileSequence = virtualLogFileSequence;
            BlockNumber = blockNumber;
        }

        /// <summary>Byte offset of the block header within the file.</summary>
        public long FileOffset { get; }

        /// <summary>Sequence number of the Virtual Log File that owns this block.</summary>
        public uint VirtualLogFileSequence { get; }

        /// <summary>The block's sector-offset identifier (the middle group of an LSN).</summary>
        public uint BlockNumber { get; }
    }

    /// <summary>
    /// A memory-resident view of a SQL Server transaction log file (.ldf) or a log
    /// backup (.trn). Provides the raw bytes plus a best-effort enumeration of log
    /// blocks. The physical layout it relies on (verified against SQL Server 2022):
    ///   * an 8 KB (0x2000) file-header page precedes the log body;
    ///   * log blocks begin at file offset 0x2000 + BlockNumber * 512;
    ///   * each block header carries its VLF sequence at +0x0C and its block number at +0x10.
    /// </summary>
    public sealed class TransactionLogFile
    {
        /// <summary>Size of the leading file-header page.</summary>
        public const int HeaderPageSize = 0x2000;

        /// <summary>Log sector / block granularity.</summary>
        public const int SectorSize = 512;

        private const uint BlockFormatMarker = 0x10000003; // u32 at block header +0x08 (parity bit may vary)

        private readonly byte[] _bytes;

        private TransactionLogFile(string path, byte[] bytes)
        {
            FilePath = path;
            _bytes = bytes;
        }

        public string FilePath { get; }

        public long Length => _bytes.LongLength;

        /// <summary>The complete file contents.</summary>
        public ReadOnlyMemory<byte> Bytes => _bytes;

        public static TransactionLogFile Open(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length < HeaderPageSize)
            {
                throw new InvalidDataException(
                    $"'{path}' is only {bytes.Length} bytes; a transaction log file is at least {HeaderPageSize}.");
            }

            return new TransactionLogFile(path, bytes);
        }

        public static TransactionLogFile FromBytes(byte[] bytes, string name = "(in-memory)") =>
            new TransactionLogFile(name, bytes ?? throw new ArgumentNullException(nameof(bytes)));

        /// <summary>
        /// Enumerates candidate log blocks by walking sector-aligned offsets and keeping
        /// those whose self-reported block number is consistent with their file position.
        /// </summary>
        public IEnumerable<LogBlock> EnumerateBlocks()
        {
            for (long offset = HeaderPageSize; offset + 0x14 <= _bytes.Length; offset += SectorSize)
            {
                var reader = new SpanReader(new ReadOnlySpan<byte>(_bytes, (int)offset, 0x14));
                uint marker = reader.PeekAndReadUInt16(0x08) | ((uint)reader.PeekAndReadUInt16(0x0A) << 16);
                if ((marker & 0x0FFFFFFF) != (BlockFormatMarker & 0x0FFFFFFF))
                {
                    continue;
                }

                uint vlfSeq = ReadUInt32(offset + 0x0C);
                uint blockNumber = ReadUInt32(offset + 0x10);
                if (vlfSeq == 0 || vlfSeq == 0xFFFFFFFF)
                {
                    continue;
                }

                // Consistency: the block claims to live at 0x2000 + blockNumber * 512.
                if ((long)HeaderPageSize + (long)blockNumber * SectorSize == offset)
                {
                    yield return new LogBlock(offset, vlfSeq, blockNumber);
                }
            }
        }

        private uint ReadUInt32(long offset) =>
            (uint)(_bytes[offset] | (_bytes[offset + 1] << 8) | (_bytes[offset + 2] << 16) | (_bytes[offset + 3] << 24));
    }
}
