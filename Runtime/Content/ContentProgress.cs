namespace Toaba
{
    /// <summary>The progress of a download.</summary>
    public readonly struct ContentProgress
    {
        /// <summary>The bytes downloaded, including those from before a resume.</summary>
        public long BytesDone { get; }

        public long BytesTotal { get; }

        internal ContentProgress(long bytesDone, long bytesTotal)
        {
            BytesDone = bytesDone;
            BytesTotal = bytesTotal;
        }
    }
}
