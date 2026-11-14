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
    }
}
