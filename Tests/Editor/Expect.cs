using System;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Toaba.Tests
{
    // NUnit's Assert.ThrowsAsync blocks the main thread, which UnityWebRequest needs.
    internal static class Expect
    {
        public static async Task<T> Throws<T>(Func<Task> call) where T : Exception
        {
            try
            {
                await call();
            }
            catch (T expected)
            {
                return expected;
            }
            Assert.Fail($"Expected {typeof(T).Name}");
            return null;
        }

        /// <summary>Waits until the condition holds, for ten seconds at most.</summary>
        public static async Task Until(Func<bool> done)
        {
            var end = DateTime.UtcNow.AddSeconds(10);
            while (!done())
            {
                Assert.That(DateTime.UtcNow, Is.LessThan(end), "Timed out");
                await Task.Yield();
            }
        }

        /// <summary>Whether the task completes within ten seconds.</summary>
        public static async Task<bool> Done(Task task) => await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) == task;
    }
}
