using System;

namespace SqlLogAnalyzer.Core.Logging
{
    /// <summary>
    /// The physical address of a row: the data file, the page within it, and the slot on
    /// that page. For a heap this stays constant across the row's whole life, so it is the
    /// key used to correlate a row's INSERT, MODIFY and DELETE log records with one another.
    /// SQL Server tools render the page part as <c>fileId:pageNumber</c>.
    /// </summary>
    public readonly struct PageSlot : IEquatable<PageSlot>
    {
        public PageSlot(ushort fileId, uint pageNumber, ushort slot)
        {
            FileId = fileId;
            PageNumber = pageNumber;
            Slot = slot;
        }

        public ushort FileId { get; }
        public uint PageNumber { get; }
        public ushort Slot { get; }

        public bool Equals(PageSlot other) =>
            FileId == other.FileId && PageNumber == other.PageNumber && Slot == other.Slot;

        public override bool Equals(object? obj) => obj is PageSlot other && Equals(other);

        public override int GetHashCode()
        {
            unchecked
            {
                int hash = FileId;
                hash = (hash * 397) ^ (int)PageNumber;
                hash = (hash * 397) ^ Slot;
                return hash;
            }
        }

        /// <summary>Renders as <c>fileId:pageNumber:slot</c> (page groups zero-padded like SSMS).</summary>
        public override string ToString() => $"{FileId:D4}:{PageNumber:D8}:{Slot}";
    }
}
