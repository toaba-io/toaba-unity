using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>A task the window runs, such as generating code or deploying functions: one at a time, with progress and cancel.</summary>
    internal static class EditorJob
    {
        static int? running;

        public static bool Idle => running == null;

        /// <summary>Says what the running job does now, such as uploading.</summary>
        public static void Step(string detail)
        {
            if (running is { } progress)
                Progress.SetDescription(progress, detail);
        }

        /// <summary>
        /// Runs <paramref name="run"/>, which answers what it did or null, and logs that. Answers it, or
        /// the explained error, or no line when the job was cancelled.
        /// </summary>
        public static async Task<(bool Failed, string Line)> RunAsync(
            string title, string detail, Func<CancellationToken, Task<string>> run, Func<Exception, string> explain)
        {
            using var cancel = new CancellationTokenSource();
            var progress = Progress.Start(title, detail, Progress.Options.Indefinite);
            running = progress;
            Progress.RegisterCancelCallback(progress, () =>
            {
                cancel.Cancel();
                return true;
            });
            try
            {
                var line = await run(cancel.Token);
                Progress.Finish(progress);
                if (line != null)
                    Debug.Log(line);
                return (false, line);
            }
            catch (OperationCanceledException)
            {
                Progress.Finish(progress, Progress.Status.Canceled);
                return (false, null);
            }
            catch (Exception error)
            {
                Progress.Finish(progress, Progress.Status.Failed);
                var line = explain(error);
                Debug.LogWarning(line);
                return (true, line);
            }
            finally
            {
                running = null;
            }
        }

        /// <summary>What every job says about an ended login, a missing resource, a missing permission, or another error.</summary>
        /// <param name="permission">What the login needs permission to do, such as "deploy the app's functions".</param>
        /// <param name="action">What failed, such as "deploy the functions".</param>
        public static string Explain(Exception error, string permission, string action) => (error as ToabaException)?.Code switch
        {
            ErrorCodes.Unauthenticated or ErrorCodes.NotFound => error.Message,
            ErrorCodes.Forbidden =>
                $"Your login needs permission to {permission}. Signing in again picks up permissions granted since you signed in.",
            var code => $"Couldn't {action} ({code ?? error.GetType().Name}). Try again.\n\n{error.Message}",
        };
    }
}
