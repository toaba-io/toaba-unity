using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>What the Generate menu items share: one runs at a time, with progress, cancel and an error dialog.</summary>
    internal static class GeneratorMenu
    {
        internal const string Settings = "Project Settings → Toaba";

        static bool running;

        public static bool Idle => !running;

        /// <param name="missing">Such as "Enter the app ID".</param>
        /// <param name="what">What is generated, such as "the game data".</param>
        public static void AskForSettings(string missing, string what)
        {
            if (EditorUtility.DisplayDialog("Toaba", $"{missing} in {Settings}, then generate {what} again.", "Open Settings", "Cancel"))
                SettingsService.OpenProjectSettings(ToabaSettingsProvider.Page);
        }

        public static async void Run(string title, string detail, Func<CancellationToken, Task> generate, Func<Exception, string> explain)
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
                await generate(cancel.Token);
                Progress.Finish(progress);
            }
            catch (OperationCanceledException)
            {
                Progress.Finish(progress, Progress.Status.Canceled);
            }
            catch (Exception error)
            {
                Progress.Finish(progress, Progress.Status.Failed);
                EditorUtility.DisplayDialog("Toaba", explain(error), "OK");
            }
            finally
            {
                running = false;
            }
        }
    }
}
