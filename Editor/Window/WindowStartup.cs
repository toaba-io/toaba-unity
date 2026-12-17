using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>Opens the Toaba window once each time the editor starts, unless the person turned it off.</summary>
    [InitializeOnLoad]
    internal static class WindowStartup
    {
        const string StartedKey = "Toaba.WindowStartup";
        const string ShowKey = "Toaba.ShowWindowAtStartup";

        static WindowStartup()
        {
            var opens = Opens(SessionState.GetBool(StartedKey, false), ShowAtStartup, Application.isBatchMode);
            SessionState.SetBool(StartedKey, true);
            if (opens)
                EditorApplication.delayCall += ToabaWindow.Open;
        }

        static bool? show;

        public static bool ShowAtStartup
        {
            get => show ??= EditorPrefs.GetBool(ShowKey, true);
            set
            {
                show = value;
                EditorPrefs.SetBool(ShowKey, value);
            }
        }

        internal static bool Opens(bool startedThisSession, bool showAtStartup, bool batchMode) =>
            !startedThisSession && showAtStartup && !batchMode;
    }
}
