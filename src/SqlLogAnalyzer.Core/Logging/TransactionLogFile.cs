using System;
using System.Collections.Generic;
using System.IO;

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
    /// A SQL Server transaction log file (.ldf) or log backup (.trn) to be scanned.
    ///
    /// It is deliberately NOT loaded into memory: a file-backed instance holds only the
    /// path and length, so files far larger than the ~2 GB a byte[]/Span can address
    /// (up to hundreds of GB) are supported — the scanner reads them in bounded windows.
    /// An in-memory instance (<see cref="FromBytes"/>) is used for tests and small buffers.
    ///
    /// Physical layout it relies on (verified against SQL Server 2022):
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
        private const int BlockScanWindow = 8 * 1024 * 1024; // read size for EnumerateBlocks on file-backed logs

        private readonly byte[]? _bytes; // set only for in-memory instances

        private TransactionLogFile(string filePath, long length, byte[]? bytes)
        {
            FilePath = filePath;
            Length = length;
            _bytes = bytes;
        }

        /// <summary>The file path, or a label for an in-memory instance.</summary>
        public string FilePath { get; }

        /// <summary>Total length of the log in bytes.</summary>
        public long Length { get; }

        /// <summary>True when this log is read on demand from disk (any size); false for in-memory.</summary>
        public bool IsFileBacked => _bytes is null;

        /// <summary>Opens a log file for scanning WITHOUT reading it into memory (supports &gt; 2 GB).</summary>
        public static TransactionLogFile Open(string path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            var info = new FileInfo(path);
            if (!info.Exists) throw new FileNotFoundException("Transaction log file not found.", path);
            if (info.Length < HeaderPageSize)
            {
                throw new InvalidDataException(
                    $"'{path}' is only {info.Length} bytes; a transaction log file is at least {HeaderPageSize}.");
            }

            return new TransactionLogFile(path, info.Length, bytes: null);
        }

        /// <summary>Wraps an in-memory buffer (tests / small logs).</summary>
        public static TransactionLogFile FromBytes(byte[] bytes, string name = "(in-memory)")
        {
            if (bytes == null) throw new ArgumentNullException(nameof(bytes));
            return new TransactionLogFile(name, bytes.LongLength, bytes);
        }

        /// <summary>
        /// Exposes the backing bytes for an in-memory instance. Returns false for a
        /// file-backed log (which may be far larger than a Span can address) — scan it
        /// through <c>LogScanner.ScanAll</c> instead.
        /// </summary>
        public bool TryGetMemory(out ReadOnlyMemory<byte> memory)
        {
            if (_bytes is not null) { memory = _bytes; return true; }
            memory = default;
            return false;
        }

        /// <summary>
        /// Enumerates candidate log blocks (sector-aligned offsets whose self-reported block
        /// number is consistent with their position). Streams the file in chunks, so it works
        /// on multi-GB logs.
        /// </summary>
        public IEnumerable<LogBlock> EnumerateBlocks()
        {
            if (_bytes is not null)
            {
                foreach (LogBlock b in ScanBlocks(_bytes, 0, _bytes.Length)) yield return b;
                yield break;
            }

            var buffer = new byte[BlockScanWindow];
            using var fs = new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read,
                1 << 20, FileOptions.SequentialScan);

            for (long baseOffset = HeaderPageSize; baseOffset + 0x14 <= Length; baseOffset += BlockScanWindow)
            {
                int want = (int)Math.Min(BlockScanWindow, Length - baseOffset);
                fs.Seek(baseOffset, SeekOrigin.Begin);
                ReadFull(fs, buffer, want);
                foreach (LogBlock b in ScanBlocks(buffer, baseOffset, want)) yield return b;
            }
        }

        private static IEnumerable<LogBlock> ScanBlocks(byte[] data, long windowFileOffset, int length)
        {
            // Block headers sit at sector-aligned file offsets; align the first candidate.
            long firstBlock = ((windowFileOffset + SectorSize - 1) / SectorSize) * SectorSize;
            for (long off = firstBlock; off + 0x14 <= windowFileOffset + length; off += SectorSize)
            {
                if (off < HeaderPageSize) continue;
                int i = (int)(off - windowFileOffset);
                uint marker = (uint)(U16(data, i + 0x08) | (U16(data, i + 0x0A) << 16));
                if ((marker & 0x0FFFFFFF) != (BlockFormatMarker & 0x0FFFFFFF)) continue;

                uint vlfSeq = U32(data, i + 0x0C);
                uint blockNumber = U32(data, i + 0x10);
                if (vlfSeq == 0 || vlfSeq == 0xFFFFFFFF) continue;
                if ((long)HeaderPageSize + (long)blockNumber * SectorSize == off)
                {
                    yield return new LogBlock(off, vlfSeq, blockNumber);
                }
            }
        }

        private static void ReadFull(Stream stream, byte[] buffer, int count)
        {
            int offset = 0;
            while (offset < count)
            {
                int n = stream.Read(buffer, offset, count - offset);
                if (n <= 0) throw new EndOfStreamException("Unexpected end of file while enumerating log blocks.");
                offset += n;
            }
        }

        private static int U16(byte[] d, int p) => d[p] | (d[p + 1] << 8);
        private static uint U32(byte[] d, int p) => (uint)(d[p] | (d[p + 1] << 8) | (d[p + 2] << 16) | (d[p + 3] << 24));
    }
}
