namespace Toaba
{
    /// <summary>What a content set's release holds and what this device still has to download.</summary>
    public readonly struct ContentUpdate
    {
        /// <summary>The files in the release.</summary>
        public int FileCount { get; }

        /// <summary>The size of the release's files.</summary>
        public long TotalBytes { get; }

        /// <summary>The files to download. Paths with the same bytes count once.</summary>
        public int DownloadCount { get; }

        /// <summary>The bytes to download, without those of files already downloaded in part.</summary>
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
