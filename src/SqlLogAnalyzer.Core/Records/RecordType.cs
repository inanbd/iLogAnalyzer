namespace SqlLogAnalyzer.Core.Records
{
    /// <summary>
    /// The record kind encoded in bits 1-3 of Status Bits A of a physical record header.
    /// </summary>
    public enum RecordType
    {
        Primary = 0,           // normal in-row data record
        Forwarded = 1,
        ForwardingStub = 2,
        Index = 3,
        Blob = 4,              // text/image/LOB fragment
        GhostIndex = 5,
        GhostData = 6,         // a deleted-but-not-yet-cleaned data record
        GhostVersion = 7,
    }
}
