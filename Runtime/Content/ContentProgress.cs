namespace Toaba
{
    /// <summary>How far a download is, over the files it has to fetch.</summary>
    public readonly struct ContentProgress
    {
        /// <summary>The bytes on the device, counting those a resumed download started with.</summary>
        public long BytesDone { get; }

        public long BytesTotal { get; }

        internal ContentProgress(long bytesDone, long bytesTotal)
        {
            BytesDone = bytesDone;
            BytesTotal = bytesTotal;
        }
    }
}
