namespace Toaba
{
    /// <summary>The size of a release, and of what this device still has to download.</summary>
    public readonly struct ContentUpdate
    {
        /// <summary>The files in the release.</summary>
        public int FileCount { get; }

        /// <summary>The size of the release's files.</summary>
        public long TotalBytes { get; }

        /// <summary>The files to download; identical files count once.</summary>
        public int DownloadCount { get; }

        /// <summary>The bytes still to download.</summary>
        public long DownloadBytes { get; }

        internal ContentUpdate(int fileCount, long totalBytes, int downloadCount, long downloadBytes)
        {
            FileCount = fileCount;
            TotalBytes = totalBytes;
            DownloadCount = downloadCount;
            DownloadBytes = downloadBytes;
        }
    }
}
