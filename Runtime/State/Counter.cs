using System;

namespace Toaba
{
    /// <summary>The value of a player's counter.</summary>
    public readonly struct Counter
    {
        internal Counter(long value, DateTimeOffset? updateTime, DateTimeOffset? expireTime)
        {
            Value = value;
            UpdateTime = updateTime;
            ExpireTime = expireTime;
        }

        /// <summary>The value; 0 when never set or expired.</summary>
        public long Value { get; }

        /// <summary>When the counter was last set; null when never.</summary>
        public DateTimeOffset? UpdateTime { get; }

        /// <summary>When <see cref="Value"/> resets to 0; null when it never does or already has.</summary>
        public DateTimeOffset? ExpireTime { get; }
    }
}
