using System;
using System.Threading;
using System.Threading.Tasks;

namespace Toaba
{
    internal static class SharedTask
    {
        /// <summary>Waits for a task that callers share. Cancelling stops the wait, not the task.</summary>
        public static async Task Wait(Task task, CancellationToken cancellation)
        {
            if (cancellation.CanBeCanceled)
            {
                var cancelled = new TaskCompletionSource<bool>();
                using (cancellation.Register(() => cancelled.TrySetCanceled()))
                    await Task.WhenAny(task, cancelled.Task);
                cancellation.ThrowIfCancellationRequested();
            }
            await task;
        }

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

    /// <summary>
    /// A task that callers asking at the same time share. The next caller starts a new one once it
    /// is done or, with keepSuccess, once it failed.
    /// </summary>
    internal sealed class SharedTask<T>
    {
        readonly Func<Task<T>> start;
        readonly bool keepSuccess;
        Task<T> task;

        public SharedTask(Func<Task<T>> start, bool keepSuccess = false)
        {
            this.start = start;
            this.keepSuccess = keepSuccess;
        }

        public bool Running => task is { IsCompleted: false };

        public async Task<T> RunAsync(CancellationToken cancellation = default)
        {
            if (task == null || (keepSuccess ? task.IsFaulted || task.IsCanceled : task.IsCompleted))
                task = start();
            var shared = task;
            await SharedTask.Wait(shared, cancellation);
            return shared.Result;
        }

        /// <summary>Makes the next caller start a new task, even while this one runs.</summary>
        public void Forget() => task = null;
    }
}
