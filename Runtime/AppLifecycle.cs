using System;
using UnityEngine;

namespace Toaba
{
    // Application.focusChanged alone misses an Android pause with the keyboard open.
    internal sealed class AppLifecycle : MonoBehaviour
    {
        public bool InForeground { get; private set; } = true;

        public event Action Paused;

        /// <summary>Raised once per return, even when pause and focus both change.</summary>
        public event Action Resumed;

        public event Action Updated;

        public event Action Destroyed;

        public static AppLifecycle Create()
        {
            var host = new GameObject("Toaba") { hideFlags = HideFlags.HideInHierarchy };
            DontDestroyOnLoad(host);
            return host.AddComponent<AppLifecycle>();
        }

        internal void Update() => Updated?.Invoke();

        void OnDestroy() => Destroyed?.Invoke();

        void OnApplicationPause(bool paused) => Changed(!paused);

        void OnApplicationFocus(bool focused) => Changed(focused);

        internal void Changed(bool active)
        {
            if (active == InForeground)
                return;
            InForeground = active;
            Events.Raise(active ? Resumed : Paused);
        }
    }
}
