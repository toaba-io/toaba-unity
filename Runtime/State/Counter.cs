using System;

namespace Toaba
{
    /// <summary>A player's counter as Toaba stored it.</summary>
    public readonly struct Counter
    {
        internal Counter(long value, DateTimeOffset? updateTime, DateTimeOffset? expireTime)
        {
            Value = value;
            UpdateTime = updateTime;
            ExpireTime = expireTime;
        }

        /// <summary>The value stored when the counter was last set; 0 when never set and once it has lapsed.</summary>
        public long Value { get; }

        /// <summary>When the counter was last set, null when never.</summary>
        public DateTimeOffset? UpdateTime { get; }

        /// <summary>When <see cref="Value"/> lapses to 0; null when it never does or has lapsed.</summary>
        public DateTimeOffset? ExpireTime { get; }
    }
}
