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
    /// Overrides the environment, bucket or tag of the Addressables profile. Set them before the first Addressables
    /// call.
    /// </summary>
    [Preserve]
    public static class ContentPath
    {
        static string environment;
        static string bucket;
        static string tag;
        static readonly Dictionary<string, string> answers = new Dictionary<string, string>();

        /// <summary>The environment to load from; null for the profile's.</summary>
        public static string Environment
        {
            get => environment;
            set
            {
                environment = value;
                answers.Clear();
            }
        }

        /// <summary>The bucket to load from; null for the profile's.</summary>
        public static string Bucket
        {
            get => bucket;
            set
            {
                bucket = value;
                answers.Clear();
            }
        }

        /// <summary>The tag to load from; null for the profile's.</summary>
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
        /// The URL of the app's content. The profile's Remote.LoadPath is
        /// <c>{Toaba.ContentPath.Url}/environments/[Toaba.Environment]/buckets/[Toaba.Bucket]/tags/[Toaba.Tag]/files/[BuildTarget]</c>.
        /// </summary>
        [Preserve]
        public static string Url => ToabaClient.IsSetUp ? ToabaClient.Shared.Content.Url : "";

        /// <summary>This platform's <c>[BuildTarget]</c>, such as StandaloneWindows64: the folder of its bundles.</summary>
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
                // Named like their build target.
                var platform => platform.ToString(),
            };
#endif

        /// <summary>
        /// Points a Toaba URL to the environment, bucket and tag set here, or to the bundle on the device. The SDK installs it
        /// at startup. A game that sets its own <see cref="Addressables.InternalIdTransformFunc"/> later calls this from it.
        /// </summary>
        public static string TransformInternalId(IResourceLocation location)
        {
            var id = Chosen(location.InternalId);
            if (location.ResourceType != typeof(IAssetBundleResource))
                return id;
            // Addressables keeps a loaded bundle under its ID, so the answer stays the same.
            if (answers.TryGetValue(location.InternalId, out var answer))
                return answer;
            return Bundle(location, id) is { } found && found.Set.TryHoldLocalPath(found.Path, out var file)
                ? answers[location.InternalId] = file
                : id;
        }

        /// <summary>
        /// Adds the app's key and a private bucket's token to requests to Toaba. The SDK installs it at startup. A game that
        /// sets its own <see cref="Addressables.WebRequestOverride"/> later calls this from it.
        /// </summary>
        public static void AddKey(UnityWebRequest request)
        {
            if (ToabaClient.IsSetUp)
                ToabaClient.Shared.Content.AddKey(request);
        }

        /// <summary>Keeps a bundle's ID the same while it is loaded, even once its file is on the device.</summary>
        internal static void Pin(string id) => answers[id] = Chosen(id);

        internal static void Unpin(string id) => answers.Remove(id);

        /// <summary>Null when the bundle isn't Toaba's.</summary>
        internal static (ContentSet Set, string Path)? Bundle(IResourceLocation location, string id)
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            // The browser downloads and caches bundles itself.
            return null;
#else
            var match = location.ResourceType == typeof(IAssetBundleResource) ? Parse(id) : Match.Empty;
            return match.Success
                ? (Content.Set(Value(match, 1), Value(match, 2), Value(match, 3)), match.Groups[4].Value)
                : ((ContentSet, string)?)null;
#endif
        }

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
