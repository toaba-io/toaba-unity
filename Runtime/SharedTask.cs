using System;
using System.Threading;
using System.Threading.Tasks;

namespace Toaba
{
    /// <summary>
    /// Concurrent callers share one run. A call after it ended starts a new one; with keepSuccess, only after a failure.
    /// </summary>
    internal sealed class SharedTask
    {
        readonly Func<Task> start;
        readonly bool keepSuccess;
        Task task;

        public SharedTask(Func<Task> start, bool keepSuccess = false)
        {
            this.start = start;
            this.keepSuccess = keepSuccess;
        }

        public bool Running => task is { IsCompleted: false };

        /// <summary>Cancelling ends the wait and leaves the task running.</summary>
        public async Task RunAsync(CancellationToken cancellation = default)
        {
            if (task == null || (keepSuccess ? task.IsFaulted || task.IsCanceled : task.IsCompleted))
                task = start();
            var shared = task;
            if (cancellation.CanBeCanceled)
            {
                var cancelled = new TaskCompletionSource<bool>();
                using (cancellation.Register(() => cancelled.TrySetCanceled()))
                    await Task.WhenAny(shared, cancelled.Task);
                cancellation.ThrowIfCancellationRequested();
            }
            await shared;
        }

        /// <summary>Makes the next caller start a new task, even while this one runs.</summary>
        public void Forget() => task = null;

        /// <summary>Drops a ToabaException: the game gets it from its next call.</summary>
        public static async void RunInBackground(Func<Task> call)
        {
            try
            {
                await call();
            }
            catch (ToabaException)
            {
            }
        }
    }
}
