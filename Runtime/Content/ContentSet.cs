using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The files of one tag of a content bucket. The device keeps the last release it downloaded
    /// in full, and moves to the tag's newer release when <see cref="DownloadAsync"/> completes.
    /// </summary>
    public sealed class ContentSet
    {
        readonly ApiClient api;
        readonly ContentStore store;
        readonly string tagPath;
        readonly Func<string> token;
        Manifest current; // the downloaded release's
        Manifest latest; // the newest seen
        Manifest pending; // the one on disk as pending
        Task<Manifest> refreshing;

        internal string Key { get; }

        /// <summary>The URL that a file's path is added to.</summary>
        internal string FilesUrl => api.Url(tagPath + "/files");

        internal ContentSet(ApiClient api, ContentStore store, string tagPath, Func<string> token)
        {
            this.api = api;
            this.store = store;
            this.tagPath = tagPath;
            this.token = token;
            Key = Crypto.Hex(Crypto.Sha256(tagPath));
            store.Open(Key);
            current = Manifest.Load(store.Current(Key));
            pending = Manifest.Load(store.Pending(Key));
            latest = pending ?? current;
        }

        /// <summary>
        /// The URL of a file in the tag's release, for loading it without downloading it first, as
        /// a game in the browser does. A private bucket's file also needs the header
        /// <c>Authorization: Bearer</c> with the bucket's token.
        /// </summary>
        public string GetUrl(string path) => api.BrowserUrl(FilePath(path), Array.Empty<(string, string)>());

        /// <summary>
        /// Where a file of the downloaded release is on the device. False when the file isn't in
        /// that release or isn't downloaded.
        /// </summary>
        public bool TryGetLocalPath(string path, out string localPath)
        {
            ContentStore.RequireFiles();
            var entry = Local(current, path);
            localPath = entry == null ? null : store.Stored(entry.Sha256);
            return entry != null;
        }

        /// <summary>
        /// As <see cref="TryGetLocalPath"/>, and also finds a file that <see cref="GetLocalPathAsync"/>
        /// downloaded from a newer release. The file is kept from eviction until the game closes.
        /// </summary>
        internal bool TryHoldLocalPath(string path, out string localPath)
        {
            ContentStore.RequireFiles();
            var entry = Local(current, path) ?? (latest == current ? null : Local(latest, path));
            localPath = entry == null ? null : store.Stored(entry.Sha256);
            if (entry != null)
                store.Hold(entry.Sha256);
            return entry != null;
        }

        ManifestEntry Local(Manifest manifest, string path) =>
            manifest?.Find(path) is { } entry && store.Has(entry) ? entry : null;

        /// <summary>
        /// Where a file is on the device, downloading and checking it first when it isn't there.
        /// The file comes from the newest release the set knows, and Toaba is asked for the tag's
        /// release when that one doesn't have the path. The set stays on the release it has.
        /// </summary>
        public async Awaitable<string> GetLocalPathAsync(
            string path, IProgress<ContentProgress> progress = null, CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            return await store.Guarded(() => DownloadFileAsync(path, progress, cancellation));
        }

        /// <summary>Asks Toaba for the tag's release and compares it with the files on the device.</summary>
        /// <param name="pathPrefix">Counts only the paths that start with it.</param>
        public async Awaitable<ContentUpdate> CheckAsync(string pathPrefix = null, CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            var entries = Under(pathPrefix, (await RefreshAsync(cancellation)).Entries);
            var missing = await Task.Run(() => store.Missing(entries));
            return new ContentUpdate(
                entries.Length,
                entries.Sum(entry => entry.SizeBytes),
                missing.Files.Count,
                missing.Files.Sum(entry => entry.SizeBytes) - missing.PartBytes);
        }

        /// <summary>
        /// Downloads the files of the tag's release that aren't on the device, checks each against
        /// its SHA-256, and moves the set to that release.
        /// </summary>
        /// <param name="pathPrefix">
        /// Downloads only the paths that start with it. The set still moves to the new release, so
        /// files outside the prefix that changed in it are missing until they're downloaded too.
        /// </param>
        public async Awaitable DownloadAsync(
            IProgress<ContentProgress> progress = null, string pathPrefix = null, CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            await store.InTurn(() => DownloadInTurnAsync(progress, pathPrefix, cancellation), cancellation);
        }

        /// <summary>Deletes the downloaded files that no set's release has any more.</summary>
        public async Awaitable CleanAsync(CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            await store.InTurn(() => Task.Run(() => store.Evict()), cancellation);
        }

        /// <summary>Removes the set from the device, keeping the files other sets use.</summary>
        public async Awaitable RemoveAsync(CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            await store.InTurn(
                () =>
                {
                    current = latest = pending = null;
                    return Task.Run(() =>
                    {
                        store.Forget(Key);
                        store.Evict();
                    });
                },
                cancellation);
        }

        async Task DownloadInTurnAsync(IProgress<ContentProgress> progress, string pathPrefix, CancellationToken cancellation)
        {
            Manifest manifest;
            for (var round = 1; ; round++)
            {
                manifest = await RefreshAsync(cancellation);
                await SavePendingAsync(manifest);
                var missing = await Task.Run(() => store.Missing(Under(pathPrefix, manifest.Entries)));
                var moved = await FetchAsync(missing.Files, missing.PartBytes, progress, cancellation);
                if (moved == null)
                    break;
                if (round == FileFetch.Rounds)
                    throw moved;
                await api.WaitAsync(TimeSpan.FromSeconds(round), cancellation);
            }
            if (manifest == current)
                return;
            await Task.Run(() => store.Switch(Key, manifest));
            current = manifest;
            pending = null;
            await Task.Run(() => store.Evict());
        }

        async Task<string> DownloadFileAsync(string path, IProgress<ContentProgress> progress, CancellationToken cancellation)
        {
            var manifest = latest;
            for (var round = 1; ; round++)
            {
                if (round > 1 || manifest?.Find(path) == null)
                    manifest = await RefreshAsync(cancellation);
                var file = manifest.Find(path)
                    ?? throw new ToabaException(ErrorCodes.NotFound, $"The tag's release has no {path}.");
                store.Hold(file.Sha256);
                if (store.Has(file))
                    return store.Stored(file.Sha256);
                store.CreateFolders();
                await SavePendingAsync(manifest);
                var moved = await store.FewAtATime(
                    () => FetchAsync(new List<ManifestEntry> { file }, store.PartLength(file), progress, cancellation),
                    cancellation);
                if (moved == null)
                    return store.Stored(file.Sha256);
                if (round == FileFetch.Rounds)
                    throw moved;
                await api.WaitAsync(TimeSpan.FromSeconds(round), cancellation);
            }
        }

        // A newer manifest than the downloaded release's is saved while its files are fetched.
        Task SavePendingAsync(Manifest manifest)
        {
            if (manifest == current || manifest == pending)
                return Task.CompletedTask;
            pending = manifest;
            return Task.Run(() => store.SavePending(Key, manifest));
        }

        // The tag's manifest, from one request for the callers that ask at the same time.
        async Task<Manifest> RefreshAsync(CancellationToken cancellation)
        {
            if (refreshing == null || refreshing.IsCompleted)
                refreshing = RefreshOnceAsync();
            var shared = refreshing;
            await SharedTask.Wait(shared, cancellation);
            return await shared;
        }

        async Task<Manifest> RefreshOnceAsync()
        {
            var known = latest;
            var response = await api.SendAsync("GET", tagPath + "/manifest", accessToken: token(), ifNoneMatch: known?.Etag);
            return latest = response.Status == 304 ? known : await Task.Run(() => Manifest.Read(response));
        }

        Task<ToabaException> FetchAsync(
            List<ManifestEntry> files, long done, IProgress<ContentProgress> progress, CancellationToken cancellation) =>
            FileFetch.FetchAsync(api, store, files, done, file => FilePath(file.Path), token, progress, cancellation);

        static ManifestEntry[] Under(string pathPrefix, ManifestEntry[] entries) => pathPrefix == null
            ? entries
            : entries.Where(entry => entry.Path.StartsWith(pathPrefix, StringComparison.Ordinal)).ToArray();

        string FilePath(string file) => tagPath + "/files/" + string.Join("/", file.Split('/').Select(Uri.EscapeDataString));
    }
}
