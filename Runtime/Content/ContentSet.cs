using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The files of a bucket's tag. The device keeps the last release it downloaded in full, until
    /// <see cref="DownloadAsync"/> completes a newer one.
    /// </summary>
    public sealed class ContentSet
    {
        readonly ApiClient api;
        readonly HashStore store;
        readonly FileFetch fetch;
        readonly string tagPath;
        readonly Func<string> token;
        readonly SharedTask refreshing;
        Manifest current; // of the downloaded release
        Manifest latest; // the newest seen
        Manifest pending; // the one on disk as pending

        internal string Key { get; }

        internal string FilesUrl => api.Url(tagPath + "/files");

        internal ContentSet(ApiClient api, HashStore store, string tagPath, Func<string> token)
        {
            this.api = api;
            this.store = store;
            this.tagPath = tagPath;
            this.token = token;
            fetch = new FileFetch(api, store, file => FilePath(((ManifestEntry)file).Path), token);
            refreshing = new SharedTask(RefreshOnceAsync);
            Key = Crypto.Hex(Crypto.Sha256(tagPath));
            var opened = store.Open<Manifest>(Key);
            current = Manifest.Checked(opened.Current);
            pending = Manifest.Checked(opened.Pending);
            latest = pending ?? current;
        }

        /// <summary>
        /// The URL of a file, for loading it without a download, as games in the browser do. A private bucket's file also
        /// needs the header <c>Authorization: Bearer</c> with the bucket's token.
        /// </summary>
        public string GetUrl(string path) => api.BrowserUrl(FilePath(path), Array.Empty<(string, string)>());

        /// <summary>The path on the device of a file of the downloaded release. False when it isn't there.</summary>
        public bool TryGetLocalPath(string path, out string localPath)
        {
            ContentService.RequireFiles();
            var entry = Local(current, path);
            localPath = entry == null ? null : store.Stored(entry.Sha256);
            return entry != null;
        }

        /// <summary>
        /// Also finds files <see cref="GetLocalPathAsync"/> got from a newer release, and keeps them until the game
        /// closes.
        /// </summary>
        internal bool TryHoldLocalPath(string path, out string localPath)
        {
            ContentService.RequireFiles();
            var entry = Local(current, path) ?? (latest == current ? null : Local(latest, path));
            localPath = entry == null ? null : store.Stored(entry.Sha256);
            if (entry != null)
                store.Hold(entry.Sha256);
            return entry != null;
        }

        ManifestEntry Local(Manifest manifest, string path) =>
            manifest?.Find(path) is { } entry && store.Has(entry) ? entry : null;

        /// <summary>
        /// The path of a file on the device, after downloading it when needed. It comes from the newest release known, and
        /// the set stays on its own release.
        /// </summary>
        /// <exception cref="ToabaException"><c>not_found</c>: the release has no such file.</exception>
        public async Awaitable<string> GetLocalPathAsync(
            string path, IProgress<ContentProgress> progress = null, CancellationToken cancellation = default)
        {
            ContentService.RequireFiles();
            return await store.Guarded(() => DownloadFileAsync(path, progress, cancellation));
        }

        /// <summary>What the tag's release holds and how much of it is still to download.</summary>
        /// <param name="pathPrefix">Counts only the paths that start with it.</param>
        public async Awaitable<ContentUpdate> CheckAsync(string pathPrefix = null, CancellationToken cancellation = default)
        {
            ContentService.RequireFiles();
            var entries = Under(pathPrefix, (await RefreshAsync(cancellation)).Entries);
            var missing = await store.MissingAsync(entries);
            return new ContentUpdate(
                entries.Length,
                entries.Sum(entry => entry.SizeBytes),
                missing.Files.Count,
                missing.Files.Sum(entry => entry.SizeBytes) - missing.PartBytes);
        }

        /// <summary>
        /// Downloads the files missing from the device, checks them, and moves the set to the tag's release.
        /// </summary>
        /// <param name="pathPrefix">
        /// Downloads only the paths that start with it. The set still moves, so changed files outside it are missing until
        /// they are downloaded too.
        /// </param>
        public async Awaitable DownloadAsync(
            IProgress<ContentProgress> progress = null, string pathPrefix = null, CancellationToken cancellation = default)
        {
            ContentService.RequireFiles();
            await store.InTurn(() => DownloadInTurnAsync(progress, pathPrefix, cancellation), cancellation);
        }

        /// <summary>Deletes files no set's release has any more.</summary>
        public async Awaitable CleanAsync(CancellationToken cancellation = default)
        {
            ContentService.RequireFiles();
            await store.InTurn(() => store.EvictAsync(), cancellation);
        }

        /// <summary>Deletes the set from the device, except files other sets use.</summary>
        public async Awaitable RemoveAsync(CancellationToken cancellation = default)
        {
            ContentService.RequireFiles();
            await store.InTurn(
                async () =>
                {
                    current = latest = pending = null;
                    await store.ForgetAsync(Key);
                    await store.EvictAsync();
                },
                cancellation);
        }

        async Task DownloadInTurnAsync(IProgress<ContentProgress> progress, string pathPrefix, CancellationToken cancellation)
        {
            var manifest = await fetch.InRoundsAsync(async _ =>
            {
                var latestManifest = await RefreshAsync(cancellation);
                await SavePendingAsync(latestManifest);
                var missing = await store.MissingAsync(Under(pathPrefix, latestManifest.Entries));
                return (latestManifest, await fetch.FetchAsync(missing.Files, missing.PartBytes, Report(progress), cancellation));
            }, cancellation);
            if (manifest == current)
                return;
            await store.SwitchAsync(Key, manifest.Hashes(), manifest);
            current = manifest;
            pending = null;
        }

        async Task<string> DownloadFileAsync(string path, IProgress<ContentProgress> progress, CancellationToken cancellation)
        {
            var manifest = latest;
            return await fetch.InRoundsAsync<string>(async round =>
            {
                if (round > 1 || manifest?.Find(path) == null)
                    manifest = await RefreshAsync(cancellation);
                var file = manifest.Find(path)
                    ?? throw new ToabaException(ErrorCodes.NotFound, $"The tag's release has no {path}.");
                store.Hold(file.Sha256);
                if (store.Has(file))
                    return (store.Stored(file.Sha256), null);
                store.CreateFolders();
                await SavePendingAsync(manifest);
                var moved = await store.FewAtATime(
                    () => fetch.FetchAsync(new StoredFile[] { file }, store.PartLength(file), Report(progress), cancellation),
                    cancellation);
                return (store.Stored(file.Sha256), moved);
            }, cancellation);
        }

        Task SavePendingAsync(Manifest manifest)
        {
            if (manifest == current || manifest == pending)
                return Task.CompletedTask;
            pending = manifest;
            return store.SavePendingAsync(Key, manifest.Hashes(), manifest);
        }

        async Task<Manifest> RefreshAsync(CancellationToken cancellation)
        {
            await refreshing.RunAsync(cancellation);
            return latest;
        }

        async Task RefreshOnceAsync()
        {
            var known = latest;
            var response = await api.SendAsync(
                "GET", tagPath + "/manifest", accessToken: token(), extra: new RequestOptions { IfNoneMatch = known?.Etag });
            latest = response.Status == 304 ? known : await Threads.Run(() => Manifest.Read(response));
        }

        static Action<long, long> Report(IProgress<ContentProgress> progress) =>
            progress == null ? (Action<long, long>)null : (done, total) => progress.Report(new ContentProgress(done, total));

        static ManifestEntry[] Under(string pathPrefix, ManifestEntry[] entries) => pathPrefix == null
            ? entries
            : entries.Where(entry => entry.Path.StartsWith(pathPrefix, StringComparison.Ordinal)).ToArray();

        string FilePath(string file) => tagPath + "/files/" + string.Join("/", file.Split('/').Select(Uri.EscapeDataString));
    }
}
