using System;
using UnityEngine;

namespace Toaba.Tests
{
    /// <summary>The game's lifecycle on an object of its own, which a test sends to the background and back.</summary>
    internal sealed class Foreground : IDisposable
    {
        readonly GameObject host = new GameObject("Toaba");

        public Foreground() => Lifecycle = host.AddComponent<AppLifecycle>();

        public AppLifecycle Lifecycle { get; }

        public void Resume()
        {
            Lifecycle.Changed(false);
            Lifecycle.Changed(true);
        }

        public void Dispose() => UnityEngine.Object.DestroyImmediate(host);
    }
}
