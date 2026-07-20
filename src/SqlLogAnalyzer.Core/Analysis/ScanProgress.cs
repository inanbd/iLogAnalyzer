namespace SqlLogAnalyzer.Core.Analysis
{
    /// <summary>
    /// Progress reported while scanning a transaction log: how far through the file the
    /// scan is and how much it has found so far. Reported once per window, so a UI can show
    /// a live, byte-accurate progress bar on a very large <c>.ldf</c>.
    /// </summary>
    public readonly struct ScanProgress
    {
        public ScanProgress(long bytesScanned, long totalBytes, int rowImagesFound, int modificationsFound)
        {
            BytesScanned = bytesScanned;
            TotalBytes = totalBytes;
            RowImagesFound = rowImagesFound;
            ModificationsFound = modificationsFound;
        }

        public long BytesScanned { get; }
        public long TotalBytes { get; }
        public int RowImagesFound { get; }
        public int ModificationsFound { get; }

        /// <summary>Fraction of the file scanned, 0..1.</summary>
        public double Fraction => TotalBytes > 0 ? (double)BytesScanned / TotalBytes : 1.0;
    }
}
