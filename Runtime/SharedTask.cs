using System;
using System.Threading;
using System.Threading.Tasks;

namespace Toaba
{
    /// <summary>
    /// A task that callers asking at the same time share. The next caller starts a new one once it
    /// is done or, with keepSuccess, once it failed.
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

        /// <summary>Joins the task, or starts it. Cancelling ends the wait and leaves the task running.</summary>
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

        /// <summary>Runs a call whose failure the game learns of from its next call, so a ToabaException is dropped.</summary>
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
