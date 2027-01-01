using System.IO;
using UnityEngine;

namespace Toaba
{
    internal interface ISecureStore
    {
        /// <summary>Null when there is none.</summary>
        string Read(string key);

        void Write(string key, string value);
        void Delete(string key);
    }

    internal static class SecureStore
    {
        public static ISecureStore ForPlatform(string appId) =>
            ForPlatform(appId, Path.Combine(Application.persistentDataPath, "Toaba", appId));

        // Checks the Editor first: a Linux Editor targeting Windows still defines UNITY_STANDALONE_WIN.
        /// <param name="name">Used in the Keychain and the browser.</param>
        /// <param name="folder">Used on the other platforms.</param>
        public static ISecureStore ForPlatform(string name, string folder)
        {
#if UNITY_EDITOR_WIN || (!UNITY_EDITOR && UNITY_STANDALONE_WIN)
            return new DpapiStore(new FileStore(folder));
#elif UNITY_EDITOR_OSX || (!UNITY_EDITOR && UNITY_STANDALONE_OSX)
            return new KeychainStore($"io.toaba.{name}");
#elif !UNITY_EDITOR && UNITY_WEBGL
            return new BrowserStore($"toaba.{name}.");
#else
            return new FileStore(folder);
#endif
        }
    }
}
