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

        /// <summary>Completes at the player's next session change.</summary>
        public static Task NextChange(PlayersService players)
        {
            var changed = new TaskCompletionSource<bool>();
            players.SessionChanged += () => changed.TrySetResult(true);
            return changed.Task;
        }

        /// <summary>Whether the task completes within ten seconds.</summary>
        public static async Task<bool> Done(Task task) => await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) == task;
    }
}
