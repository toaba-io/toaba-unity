using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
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
    /// Where Addressables loads Toaba's content from. The Addressables profile builds the environment,
    /// bucket and tag into the content's URLs; a game that sets them here, before the first
    /// Addressables call, loads from those instead.
    /// </summary>
    [Preserve]
    public static class ContentPath
    {
        static string environment;
        static string bucket;
        static string tag;
        static readonly Dictionary<string, string> answers = new Dictionary<string, string>();

        /// <summary>The environment to load from in place of the profile's; null keeps the profile's.</summary>
        public static string Environment
        {
            get => environment;
            set
            {
                environment = value;
                answers.Clear();
            }
        }

        /// <summary>The bucket to load from in place of the profile's; null keeps the profile's.</summary>
        public static string Bucket
        {
            get => bucket;
            set
            {
                bucket = value;
                answers.Clear();
            }
        }

        /// <summary>The tag to load from in place of the profile's; null keeps the profile's.</summary>
        public static string Tag
        {
            get => tag;
            set
            {
                tag = value;
                answers.Clear();
            }
        }

        /// <summary>
        /// The URL of the app's content, for an Addressables profile: Remote.LoadPath is
        /// <c>{Toaba.ContentPath.Url}/environments/[Toaba.Environment]/buckets/[Toaba.Bucket]/tags/[Toaba.Tag]/files/[BuildTarget]</c>.
        /// </summary>
        [Preserve]
        public static string Url => ToabaClient.IsSetUp ? ToabaClient.Shared.Content.Url : "";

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

        /// <summary>
        /// For <see cref="Addressables.InternalIdTransformFunc"/>: a Toaba URL with the environment,
        /// bucket and tag set here, and the file on the device for a bundle that's downloaded, so
        /// Addressables counts nothing to download for it. Chained at startup; a game that assigns
        /// the function after that calls this from its own.
        /// </summary>
        public static string TransformInternalId(IResourceLocation location)
        {
            var id = Chosen(location.InternalId);
            if (location.ResourceType != typeof(IAssetBundleResource))
                return id;
            // Addressables keeps a loaded bundle under the ID it had, so an answer isn't changed.
            if (answers.TryGetValue(location.InternalId, out var answer))
                return answer;
            return Bundle(location, id) is { } found && found.Set.TryHoldLocalPath(found.Path, out var file)
                ? answers[location.InternalId] = file
                : id;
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
        internal static void Pin(string id) => answers[id] = Chosen(id);

        internal static void Unpin(string id) => answers.Remove(id);

        /// <summary>The set and path of a bundle Addressables loads from <paramref name="id"/>, or null when it isn't one of Toaba's.</summary>
        internal static (ContentSet Set, string Path)? Bundle(IResourceLocation location, string id)
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            // The browser can't load a bundle from a file. It downloads and caches the bundle itself.
            return null;
#else
            var match = location.ResourceType == typeof(IAssetBundleResource) ? Parse(id) : Match.Empty;
            return match.Success
                ? (Content.Set(Value(match, 1), Value(match, 2), Value(match, 3)), match.Groups[4].Value)
                : ((ContentSet, string)?)null;
#endif
        }

        // A Toaba URL, with the set set here in place of the one it has.
        static string Chosen(string id)
        {
            var match = environment == null && bucket == null && tag == null ? Match.Empty : Parse(id);
            return match.Success
                ? $"{Url}/environments/{Uri.EscapeDataString(environment ?? Value(match, 1))}"
                  + $"/buckets/{Uri.EscapeDataString(bucket ?? Value(match, 2))}"
                  + $"/tags/{Uri.EscapeDataString(tag ?? Value(match, 3))}/files/{match.Groups[4].Value}{match.Groups[5].Value}"
                : id;
        }

        static Match Parse(string id) =>
            ToabaClient.IsSetUp
                ? Regex.Match(id, "^" + Regex.Escape(Url) + "/environments/([^/?]+)/buckets/([^/?]+)/tags/([^/?]+)/files/([^?]*)(.*)$")
                : Match.Empty;

        static string Value(Match match, int group) => Uri.UnescapeDataString(match.Groups[group].Value);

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
            answers.Clear();
        }
    }
}
