using System;
using System.Globalization;

namespace SqlLogAnalyzer.Core.Logging
{
    /// <summary>
    /// A Log Sequence Number: the address of a log record, composed of the containing
    /// Virtual Log File's sequence number, the log block number (a 512-byte sector
    /// offset), and the record's slot within that block. Rendered by SQL Server tools
    /// as three colon-separated hex groups, e.g. <c>0000002a:000001c0:0002</c>.
    /// </summary>
    public readonly struct LogSequenceNumber : IEquatable<LogSequenceNumber>, IComparable<LogSequenceNumber>
    {
        public LogSequenceNumber(uint virtualLogFileSequence, uint logBlockNumber, ushort slot, bool slotKnown = true)
        {
            VirtualLogFileSequence = virtualLogFileSequence;
            LogBlockNumber = logBlockNumber;
            Slot = slot;
            SlotKnown = slotKnown;
        }

        /// <summary>A block-granularity LSN whose in-block slot has not been resolved.</summary>
        public static LogSequenceNumber AtBlock(uint virtualLogFileSequence, uint logBlockNumber) =>
            new LogSequenceNumber(virtualLogFileSequence, logBlockNumber, 0, slotKnown: false);

        public uint VirtualLogFileSequence { get; }
        public uint LogBlockNumber { get; }
        public ushort Slot { get; }

        /// <summary>
        /// False when the slot could not be resolved from a raw scan (resolving it needs
        /// full sequential enumeration of every record in the block). The VLF sequence and
        /// block number are always exact.
        /// </summary>
        public bool SlotKnown { get; }

        /// <summary>Renders as SQL Server's canonical colon-separated hex form; an unresolved slot shows as <c>????</c>.</summary>
        public override string ToString() =>
            $"{VirtualLogFileSequence:x8}:{LogBlockNumber:x8}:{(SlotKnown ? Slot.ToString("x4") : "????")}";

        /// <summary>Renders as the decimal:decimal:decimal form some tools display.</summary>
        public string ToDecimalString() =>
            $"{VirtualLogFileSequence}:{LogBlockNumber}:{(SlotKnown ? Slot.ToString() : "?")}";

        public bool Equals(LogSequenceNumber other) =>
            VirtualLogFileSequence == other.VirtualLogFileSequence &&
            LogBlockNumber == other.LogBlockNumber &&
            Slot == other.Slot;

        public override bool Equals(object? obj) => obj is LogSequenceNumber other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = (int)VirtualLogFileSequence;
                hash = (hash * 397) ^ (int)LogBlockNumber;
                hash = (hash * 397) ^ Slot;
                return hash;
            }
        }

        public int CompareTo(LogSequenceNumber other)
        {
            int c = VirtualLogFileSequence.CompareTo(other.VirtualLogFileSequence);
            if (c != 0) return c;
            c = LogBlockNumber.CompareTo(other.LogBlockNumber);
            return c != 0 ? c : Slot.CompareTo(other.Slot);
        }

        /// <summary>Sorts by (VLF, block) then by file offset — the reliable raw-scan order.</summary>
        public int CompareByBlock(LogSequenceNumber other)
        {
            int c = VirtualLogFileSequence.CompareTo(other.VirtualLogFileSequence);
            return c != 0 ? c : LogBlockNumber.CompareTo(other.LogBlockNumber);
        }

        /// <summary>Parses a colon-separated hex LSN such as <c>0000002a:000001c0:0002</c>.</summary>
        public static LogSequenceNumber ParseHex(string text)
        {
            if (text == null) throw new ArgumentNullException(nameof(text));
            string[] parts = text.Split(':');
            if (parts.Length != 3)
            {
                throw new FormatException($"Expected three colon-separated groups, got '{text}'.");
            }

            return new LogSequenceNumber(
                uint.Parse(parts[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                uint.Parse(parts[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                ushort.Parse(parts[2], NumberStyles.HexNumber, CultureInfo.InvariantCulture));
        }
    }
}
