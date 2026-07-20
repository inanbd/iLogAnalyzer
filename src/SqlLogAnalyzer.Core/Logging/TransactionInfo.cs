using System;

namespace SqlLogAnalyzer.Core.Logging
{
    /// <summary>A transaction identifier, rendered by SQL Server tools as <c>high:low</c> hex.</summary>
    public readonly struct TransactionId : IEquatable<TransactionId>
    {
        public TransactionId(ushort high, uint low)
        {
            High = high;
            Low = low;
        }

        public ushort High { get; }
        public uint Low { get; }

        public bool IsZero => High == 0 && Low == 0;

        public bool Equals(TransactionId other) => High == other.High && Low == other.Low;
        public override bool Equals(object? obj) => obj is TransactionId other && Equals(other);
        public override int GetHashCode() => unchecked(((int)Low * 397) ^ High);
        public override string ToString() => $"{High:x4}:{Low:x8}";
    }

    /// <summary>
    /// Metadata for a transaction, reconstructed from its <c>LOP_BEGIN_XACT</c> record:
    /// when it began, the session (SPID) that ran it, and its name (the statement type or
    /// <c>user_transaction</c>). This is what lets each row change carry a timestamp and a
    /// user/session, and what date-range filtering keys off.
    /// </summary>
    public sealed class TransactionInfo
    {
        public TransactionInfo(TransactionId id, DateTime? beginTime, int spid, string name, byte[]? sid = null)
        {
            Id = id;
            BeginTime = beginTime;
            Spid = spid;
            Name = name;
            Sid = sid ?? Array.Empty<byte>();
        }

        public TransactionId Id { get; }

        /// <summary>When the transaction began (from the begin record's datetime), if known.</summary>
        public DateTime? BeginTime { get; }

        /// <summary>The session id (SPID) that ran the transaction.</summary>
        public int Spid { get; }

        /// <summary>The transaction name (e.g. the statement verb, or <c>user_transaction</c>).</summary>
        public string Name { get; }

        /// <summary>The owner's security identifier bytes (login mapping requires the server; may be empty).</summary>
        public byte[] Sid { get; }

        public override string ToString() =>
            $"{Id}  {(BeginTime?.ToString("yyyy-MM-dd HH:mm:ss.fff") ?? "?")}  spid={Spid}  {Name}";
    }
}
