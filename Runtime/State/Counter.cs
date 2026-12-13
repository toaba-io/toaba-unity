using System;

namespace Toaba
{
    /// <summary>A player's counter as Toaba stored it.</summary>
    public readonly struct Counter
    {
        internal Counter(long value, DateTimeOffset? updateTime)
        {
            Value = value;
            UpdateTime = updateTime;
        }

        /// <summary>The value stored when the counter was last set, 0 when never. Resets are not applied.</summary>
        public long Value { get; }

        /// <summary>When the counter was last set, null when never.</summary>
        public DateTimeOffset? UpdateTime { get; }
    }
}
