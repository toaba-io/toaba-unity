using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Toaba.Http;
using UnityEngine;
using UnityEngine.Networking;

namespace Toaba
{
    /// <summary>The app's released content, downloaded to the device and kept up to date.</summary>
    public sealed class ContentService
    {
        readonly string appId;
        readonly ApiClient api;
        readonly HashStore store;
        readonly Dictionary<string, ContentSet> sets = new Dictionary<string, ContentSet>();
        readonly Dictionary<string, string> tokens = new Dictionary<string, string>();

        internal ContentService(string appId, ApiClient api, string folder = null, Func<string, long?> freeSpace = null)
        {
            this.appId = appId;
            this.api = api;
            store = new HashStore(
                folder ?? Path.Combine(Application.persistentDataPath, "Toaba", "Content", appId),
                freeSpace ?? Disk.FreeSpace);
        }

        /// <summary>The files of a bucket's tag, such as <c>Set("production", "main", "latest")</c>.</summary>
        public ContentSet Set(string environment, string bucket, string tag)
        {
            var bucketPath = BucketPath(environment, bucket);
            var path = bucketPath + $"/tags/{Escaped(tag, nameof(tag))}";
            if (!sets.TryGetValue(path, out var set))
                sets[path] = set = new ContentSet(
                    api, store, path, () => tokens.TryGetValue(bucketPath, out var token) ? token : null);
            return set;
        }

        /// <summary>
        /// Gives the token, such as <c>toaba_bkt_...</c>, that reads a private bucket. Every set of
        /// the bucket sends it from then on; null stops sending it.
        /// </summary>
        public void SetBucketToken(string environment, string bucket, string token)
        {
            var path = BucketPath(environment, bucket);
            if (string.IsNullOrWhiteSpace(token))
                tokens.Remove(path);
            else
                tokens[path] = token.Trim();
        }

        /// <summary>
        /// Removes from the device every set that <see cref="Set"/> hasn't opened since the game
        /// started, keeping the files the opened sets use. Call it after opening the sets the game uses.
        /// </summary>
        public async Awaitable RemoveUnusedSetsAsync(CancellationToken cancellation = default)
        {
            RequireFiles();
            var open = sets.Values.Select(set => set.Key).ToArray();
            await store.InTurn(() => store.EvictAsync(open), cancellation);
        }

        /// <summary>Content is downloaded to files, which a game in the browser keeps in memory.</summary>
        internal static void RequireFiles()
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            throw new NotSupportedException(
                "Content isn't downloaded in the browser, where files are held in memory. Load it from ContentSet.GetUrl.");
#endif
        }

        internal void AddKey(UnityWebRequest request)
        {
            api.AddKey(request);
            foreach (var bucket in tokens)
                if (request.url.StartsWith(api.Url(bucket.Key) + "/", StringComparison.Ordinal))
                    request.SetRequestHeader("Authorization", "Bearer " + bucket.Value);
        }

        /// <summary>The URL every set's files are under.</summary>
        internal string Url => api.Url(AppPath);

        string AppPath => $"/v1/content/apps/{Uri.EscapeDataString(appId)}";

        string BucketPath(string environment, string bucket) =>
            AppPath
            + $"/environments/{Escaped(environment, nameof(environment))}"
            + $"/buckets/{Escaped(bucket, nameof(bucket))}";

        static string Escaped(string value, string name) => Uri.EscapeDataString(ToabaClient.Required(value, name));
    }
}
