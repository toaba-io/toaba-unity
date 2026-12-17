using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>What the generators share: one runs at a time, with progress and cancel.</summary>
    internal static class GeneratorMenu
    {
        internal const string Settings = "Project Settings → Toaba";

        static bool running;

        public static bool Idle => !running;

        /// <summary>For a menu item: shows the explained error in a dialog.</summary>
        public static async void Run(string title, string detail, Func<CancellationToken, Task<string>> generate, Func<Exception, string> explain)
        {
            var (failed, line) = await RunAsync(title, detail, generate, explain);
            if (failed)
                EditorUtility.DisplayDialog("Toaba", line, "OK");
        }

        /// <summary>
        /// Runs <paramref name="generate"/>, which answers what it wrote, and logs that. Answers it, or
        /// the explained error, or no line when the generation was cancelled.
        /// </summary>
        public static async Task<(bool Failed, string Line)> RunAsync(
            string title, string detail, Func<CancellationToken, Task<string>> generate, Func<Exception, string> explain)
        {
            running = true;
            using var cancel = new CancellationTokenSource();
            var progress = Progress.Start(title, detail, Progress.Options.Indefinite);
            Progress.RegisterCancelCallback(progress, () =>
            {
                cancel.Cancel();
                return true;
            });
            try
            {
                var line = await generate(cancel.Token);
                Progress.Finish(progress);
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
                return (true, explain(error));
            }
            finally
            {
                running = false;
            }
        }
    }
}
