using SqlLogAnalyzer.Core.Logging;

namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// A raw <c>LOP_MODIFY_ROW</c> delta lifted from the log: the row it targets
    /// (<see cref="Location"/>), the byte range within the row that changed
    /// (<see cref="OffsetInRow"/> .. + <c>OldBytes.Length</c>), and the before / after
    /// bytes. On its own a delta is not human‑readable — it is overlaid onto the row's
    /// full image by <see cref="RowReconstructor"/> to yield typed old / new values.
    /// </summary>
    public sealed class RawRowModification
    {
        public RawRowModification(
            PageSlot location,
            LogSequenceNumber lsn,
            int offsetInRow,
            byte[] oldBytes,
            byte[] newBytes,
            long fileOffset,
            TransactionId transactionId = default)
        {
            Location = location;
            Lsn = lsn;
            OffsetInRow = offsetInRow;
            OldBytes = oldBytes;
            NewBytes = newBytes;
            FileOffset = fileOffset;
            TransactionId = transactionId;
        }

        public PageSlot Location { get; }
        public LogSequenceNumber Lsn { get; }

        /// <summary>The transaction that made this change.</summary>
        public TransactionId TransactionId { get; }

        /// <summary>Byte offset within the physical row record where the change begins.</summary>
        public int OffsetInRow { get; }

        /// <summary>The bytes as they were before the update.</summary>
        public byte[] OldBytes { get; }

        /// <summary>The bytes as they were after the update (same length as <see cref="OldBytes"/>).</summary>
        public byte[] NewBytes { get; }

        /// <summary>Byte offset of the log record within the file (used to order changes).</summary>
        public long FileOffset { get; }

        public int Length => OldBytes.Length;
    }
}
