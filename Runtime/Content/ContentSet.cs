using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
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
        const int Attempts = 4;
        const int Rounds = 3;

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
                if (round == Rounds)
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
                if (round == Rounds)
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

        // Downloads a few files at a time. Returns null when they all match the manifest, or why
        // the manifest looks old: a file that doesn't match it or is gone means the tag moved.
        async Task<ToabaException> FetchAsync(
            List<ManifestEntry> files, long done, IProgress<ContentProgress> progress, CancellationToken cancellation)
        {
            var total = files.Sum(file => file.SizeBytes);
            store.RequireSpace(total - done);
            var queue = new Queue<ManifestEntry>(files);
            ToabaException moved = null;
            Exception failure = null;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

            void Add(long bytes)
            {
                done += bytes;
                progress?.Report(new ContentProgress(done, total));
            }

            async Task WorkAsync()
            {
                while (queue.Count > 0 && moved == null && failure == null)
                {
                    try
                    {
                        var file = queue.Dequeue();
                        var stale = await store.OneAtATime(file.Sha256, () => FetchFileAsync(file, Add, stop.Token));
                        moved ??= stale;
                    }
                    catch (Exception error)
                    {
                        failure ??= error;
                        stop.Cancel();
                    }
                }
            }

            if (files.Count > 0)
                Add(0);
            await Task.WhenAll(Enumerable.Range(0, Math.Min(ContentStore.ParallelDownloads, files.Count)).Select(_ => WorkAsync()));
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
            return moved;
        }

        // Returns null when the file's bytes match the manifest, or why the manifest looks old.
        // The bytes are stored under the hash they have, so a file of the release the tag moved
        // to isn't downloaded twice.
        async Task<ToabaException> FetchFileAsync(ManifestEntry file, Action<long> add, CancellationToken cancellation)
        {
            var reported = store.PartLength(file);

            void Report(long length)
            {
                add(length - reported);
                reported = length;
            }

            if (store.Has(file))
            {
                Report(file.SizeBytes);
                return null;
            }
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (!store.HasWholePart(file))
                        await api.DownloadAsync(FilePath(file.Path), store.Part(file.Sha256), Report, token(), cancellation);
                    return await Task.Run(() => store.Keep(file.Sha256)) == file.Sha256
                        ? null
                        : new ToabaException(ErrorCodes.HashMismatch, $"{file.Path} doesn't match its SHA-256 in the manifest.");
                }
                catch (ToabaException error) when (attempt < Attempts && CanRetry(error))
                {
                    Report(store.PartLength(file));
                    await api.WaitAsync(TimeSpan.FromSeconds(1 << (attempt - 1)), cancellation);
                }
                catch (ToabaException error) when (error.Status == 404)
                {
                    return error;
                }
            }
        }

        static ManifestEntry[] Under(string pathPrefix, ManifestEntry[] entries) => pathPrefix == null
            ? entries
            : entries.Where(entry => entry.Path.StartsWith(pathPrefix, StringComparison.Ordinal)).ToArray();

        // An error with one of Toaba's codes, such as not_found, is final.
        static bool CanRetry(ToabaException error) =>
            error.Code == ErrorCodes.NetworkError || error.Code == ErrorCodes.UnexpectedResponse
            || error.Status == 408 || error.Status == 429 || error.Status >= 500;

        string FilePath(string file) => tagPath + "/files/" + string.Join("/", file.Split('/').Select(Uri.EscapeDataString));
    }
}
