using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.Networking;
using UnityEngine.ResourceManagement;
using UnityEngine.ResourceManagement.ResourceLocations;
using UnityEngine.ResourceManagement.ResourceProviders;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>
    /// The content set Addressables loads from. It starts as the one in Project Settings → Toaba;
    /// to load from another, set it before the first Addressables call.
    /// </summary>
    [Preserve]
    public static class ContentPath
    {
        static string environment;
        static string bucket;
        static string tag;
        static ContentSet set;
        static string bundlePrefix;
        static readonly Dictionary<string, string> answers = new Dictionary<string, string>();

        /// <summary>The set's environment; the one in Project Settings → Toaba until set.</summary>
        public static string Environment
        {
            get => environment ?? ToabaSettings.Load()?.ContentEnvironment;
            set
            {
                environment = value;
                Invalidate();
            }
        }

        /// <summary>The set's bucket; the one in Project Settings → Toaba until set.</summary>
        public static string Bucket
        {
            get => bucket ?? ToabaSettings.Load()?.ContentBucket;
            set
            {
                bucket = value;
                Invalidate();
            }
        }

        /// <summary>The set's tag; the one in Project Settings → Toaba until set.</summary>
        public static string Tag
        {
            get => tag ?? ToabaSettings.Load()?.ContentTag;
            set
            {
                tag = value;
                Invalidate();
            }
        }

        /// <summary>The set of <see cref="Environment"/>, <see cref="Bucket"/> and <see cref="Tag"/>.</summary>
        public static ContentSet Set => set ??= Content.Set(Environment, Bucket, Tag);

        /// <summary>
        /// The URL the set's files are under, for an Addressables profile:
        /// <c>{Toaba.ContentPath.LoadPath}/[BuildTarget]</c>.
        /// </summary>
        [Preserve]
        public static string LoadPath => Set.FilesUrl;

        /// <summary>
        /// What the profile's <c>[BuildTarget]</c> is on this platform, such as StandaloneWindows64:
        /// the folder of this platform's bundles in the set.
        /// </summary>
        public static string BuildTarget =>
#if UNITY_EDITOR
            UnityEditor.EditorUserBuildSettings.activeBuildTarget.ToString();
#else
            Application.platform switch
            {
                RuntimePlatform.WindowsPlayer or RuntimePlatform.WindowsServer =>
                    IntPtr.Size == 8 ? "StandaloneWindows64" : "StandaloneWindows",
                RuntimePlatform.OSXPlayer or RuntimePlatform.OSXServer => "StandaloneOSX",
                RuntimePlatform.LinuxPlayer or RuntimePlatform.LinuxServer => "StandaloneLinux64",
                RuntimePlatform.IPhonePlayer => "iOS",
                RuntimePlatform.WebGLPlayer => "WebGL",
                RuntimePlatform.WSAPlayerX86 or RuntimePlatform.WSAPlayerX64 or RuntimePlatform.WSAPlayerARM => "WSAPlayer",
                var platform when platform.ToString().StartsWith("EmbeddedLinux", StringComparison.Ordinal) => "EmbeddedLinux",
                var platform when platform.ToString().StartsWith("QNX", StringComparison.Ordinal) => "QNX",
                // The other platforms have the build target's name.
                var platform => platform.ToString(),
            };
#endif

        // What a bundle's URL starts with, or "" when no set is chosen: Addressables is then used
        // without Toaba's content.
        static string BundlePrefix => bundlePrefix ??=
            ToabaClient.IsSetUp && !string.IsNullOrWhiteSpace(Environment) && !string.IsNullOrWhiteSpace(Bucket)
            && !string.IsNullOrWhiteSpace(Tag)
                ? LoadPath + "/"
                : "";

        /// <summary>
        /// For <see cref="Addressables.InternalIdTransformFunc"/>: the file on the device for a bundle
        /// that's downloaded, so Addressables counts nothing to download for it, and the location's
        /// own ID for everything else. Chained at startup; a game that assigns the function after
        /// that calls this from its own.
        /// </summary>
        public static string TransformInternalId(IResourceLocation location)
        {
            if (location.ResourceType != typeof(IAssetBundleResource))
                return location.InternalId;
            // Addressables keeps a loaded bundle under the ID it had, so an answer isn't changed.
            if (answers.TryGetValue(location.InternalId, out var answer))
                return answer;
            var path = BundlePath(location, location.InternalId);
            if (path == null || !Set.TryHoldLocalPath(path, out var file))
                return location.InternalId;
            return answers[location.InternalId] = file;
        }

        /// <summary>
        /// For <see cref="Addressables.WebRequestOverride"/>: adds the app's key to a request to
        /// Toaba, and a private bucket's token to a request for its files. Chained at startup; a game
        /// that assigns the override after that calls this from its own.
        /// </summary>
        public static void AddKey(UnityWebRequest request)
        {
            if (ToabaClient.IsSetUp)
                ToabaClient.Shared.Content.AddKey(request);
        }

        /// <summary>
        /// Keeps a bundle on its URL while the provider has it loaded from there. Until it's
        /// released, Addressables counts its whole size as still to download.
        /// </summary>
        internal static void Pin(string id) => answers[id] = id;

        internal static void Unpin(string id) => answers.Remove(id);

        /// <summary>The path in the set of a bundle Addressables loads from <paramref name="id"/>, or null when it isn't one.</summary>
        internal static string BundlePath(IResourceLocation location, string id)
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            // The browser can't load a bundle from a file. It downloads and caches the bundle itself.
            return null;
#else
            var prefix = location.ResourceType == typeof(IAssetBundleResource) ? BundlePrefix : "";
            if (prefix.Length == 0 || !id.StartsWith(prefix, StringComparison.Ordinal))
                return null;
            var query = id.IndexOf('?');
            return query < 0 ? id.Substring(prefix.Length) : id.Substring(prefix.Length, query - prefix.Length);
#endif
        }

        internal static void Install(ResourceManager manager)
        {
            var transform = manager.InternalIdTransformFunc;
            manager.InternalIdTransformFunc = location =>
            {
                var id = TransformInternalId(location);
                return transform == null || id != location.InternalId ? id : transform(location);
            };
            var request = manager.WebRequestOverride;
            manager.WebRequestOverride = web =>
            {
                request?.Invoke(web);
                AddKey(web);
            };
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Install() => Install(Addressables.ResourceManager);

        // Statics survive entering Play Mode when domain reload is off.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        internal static void Reset()
        {
            environment = bucket = tag = null;
            Invalidate();
        }

        static void Invalidate()
        {
            set = null;
            bundlePrefix = null;
            answers.Clear();
        }
    }
}
