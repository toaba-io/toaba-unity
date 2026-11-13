using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba.Tests
{
    internal static class Instant
    {
        /// <summary>A wait for ApiClient that returns at once and records how long it was asked to wait.</summary>
        public static Func<TimeSpan, CancellationToken, Awaitable> Wait(List<TimeSpan> waits) => (wait, _) =>
        {
            waits.Add(wait);
            var done = new AwaitableCompletionSource();
            done.SetResult();
            return done.Awaitable;
        };
    }
}
