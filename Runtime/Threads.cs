using System;
using System.Threading.Tasks;

namespace Toaba
{
    internal static class Threads
    {
        /// <summary>Runs work off the main thread, or on it in the browser, which has no threads.</summary>
        public static Task<T> Run<T>(Func<T> work)
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            try
            {
                return Task.FromResult(work());
            }
            catch (Exception error)
            {
                return Task.FromException<T>(error);
            }
#else
            return Task.Run(work);
#endif
        }

        public static Task Run(Action work) => Run(() =>
        {
            work();
            return true;
        });
    }
}
