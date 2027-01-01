using System;
using System.Threading.Tasks;
#if !UNITY_EDITOR && UNITY_WEBGL
using UnityEngine;
#endif

namespace Toaba
{
    // Runs heavy work off the main thread. The browser has no threads, so there the work pauses between frames.
    internal static class Threads
    {
        public static Task<T> Run<T>(Func<T> work) => RunAsync(() => Task.FromResult(work()));

        public static Task Run(Action work) => Run(() =>
        {
            work();
            return true;
        });

        public static Task RunAsync(Func<Task> work) => RunAsync(async () =>
        {
            await work();
            return true;
        });

        public static Task<T> RunAsync<T>(Func<Task<T>> work)
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            try
            {
                return work();
            }
            catch (Exception error)
            {
                return Task.FromException<T>(error);
            }
#else
            return Task.Run(work);
#endif
        }

        /// <summary>In the browser, waits for the next frame; elsewhere, returns at once.</summary>
        public static Task Pause()
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            return NextFrameAsync();
#else
            return Task.CompletedTask;
#endif
        }

#if !UNITY_EDITOR && UNITY_WEBGL
        static async Task NextFrameAsync() => await Awaitable.NextFrameAsync();
#endif
    }
}
