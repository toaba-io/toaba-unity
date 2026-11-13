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
        const int ParallelDownloads = 8;
        const int Attempts = 4;
        const int Rounds = 3;

        readonly ApiClient api;
        readonly ContentStore store;
        readonly string tagPath;
        Manifest current; // the downloaded release's
        Manifest latest; // the newest seen

        internal string Key { get; }

        internal ContentSet(ApiClient api, ContentStore store, string tagPath)
        {
            this.api = api;
            this.store = store;
            this.tagPath = tagPath;
            Key = Crypto.Hex(Crypto.Sha256(tagPath));
            store.Open(Key);
            current = Manifest.Load(store.Current(Key));
            latest = Manifest.Load(store.Pending(Key)) ?? current;
        }

        /// <summary>
        /// The URL of a file in the tag's release, for loading it without downloading it first, as
        /// a game in the browser does.
        /// </summary>
        public string GetUrl(string path) => api.BrowserUrl(FilePath(path), Array.Empty<(string, string)>());

        /// <summary>
        /// Where a file of the downloaded release is on the device. False when the file isn't in
        /// that release or isn't downloaded.
        /// </summary>
        public bool TryGetLocalPath(string path, out string localPath)
        {
            ContentStore.RequireFiles();
            var entry = current?.Find(path);
            localPath = entry != null && store.Has(entry) ? store.Stored(entry.Sha256) : null;
            return localPath != null;
        }

        /// <summary>Asks Toaba for the tag's release and compares it with the files on the device.</summary>
        public async Awaitable<ContentUpdate> CheckAsync(CancellationToken cancellation = default)
        {
            ContentStore.RequireFiles();
            var entries = (await RefreshAsync(cancellation)).Entries;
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
            await store.InTurn(() => DownloadInTurnAsync(progress, pathPrefix ?? "", cancellation), cancellation);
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
                async () =>
                {
                    await Task.Run(() =>
                    {
                        store.Forget(Key);
                        store.Evict();
                    });
                    current = latest = null;
                },
                cancellation);
        }

        async Task DownloadInTurnAsync(IProgress<ContentProgress> progress, string pathPrefix, CancellationToken cancellation)
        {
            Manifest manifest;
            for (var round = 1; ; round++)
            {
                manifest = await RefreshAsync(cancellation);
                if (manifest != current)
                    await Task.Run(() => manifest.Save(store.Pending(Key)));
                var missing = await Task.Run(() => store.Missing(
                    manifest.Entries.Where(entry => entry.Path.StartsWith(pathPrefix, StringComparison.Ordinal))));
                var moved = await FetchAsync(missing.Files, missing.PartBytes, progress, cancellation);
                if (moved == null)
                    break;
                if (round == Rounds)
                    throw moved;
                await api.WaitAsync(TimeSpan.FromSeconds(round), cancellation);
            }
            if (manifest == current)
                return;
            store.Switch(Key);
            current = manifest;
            await Task.Run(() => store.Evict());
        }

        // The tag's manifest, which is the one held when Toaba says it hasn't changed.
        async Task<Manifest> RefreshAsync(CancellationToken cancellation)
        {
            var held = latest;
            var response = await api.SendAsync(
                "GET", tagPath + "/manifest", cancellation: cancellation, ifNoneMatch: held?.Etag);
            return latest = response.Status == 304 ? held : await Task.Run(() => Manifest.Read(response));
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
                        var stale = await FetchFileAsync(queue.Dequeue(), Add, stop.Token);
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
            await Task.WhenAll(Enumerable.Range(0, Math.Min(ParallelDownloads, files.Count)).Select(_ => WorkAsync()));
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

            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    if (!store.HasWholePart(file))
                        await api.DownloadAsync(FilePath(file.Path), store.Part(file.Sha256), Report, cancellation);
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

        // An error with one of Toaba's codes, such as not_found, is final.
        static bool CanRetry(ToabaException error) =>
            error.Code == ErrorCodes.NetworkError || error.Code == ErrorCodes.UnexpectedResponse
            || error.Status == 408 || error.Status == 429 || error.Status >= 500;

        string FilePath(string file) => tagPath + "/files/" + string.Join("/", file.Split('/').Select(Uri.EscapeDataString));
    }
}
