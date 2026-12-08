using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;

namespace Toaba
{
    // Downloads files named by their SHA-256 into a store, a few at a time, retrying failures
    // that can pass.
    internal sealed class FileFetch
    {
        const int Rounds = 3;
        const int Attempts = 4;

        readonly ApiClient api;
        readonly HashStore store;
        readonly Func<StoredFile, string> path;
        readonly Func<string> token;

        /// <param name="path">The API path a file is downloaded from.</param>
        /// <param name="token">The access token for each request, if any.</param>
        public FileFetch(ApiClient api, HashStore store, Func<StoredFile, string> path, Func<string> token = null)
        {
            this.api = api;
            this.store = store;
            this.path = path;
            this.token = token ?? (() => null);
        }

        /// <summary>
        /// Runs <paramref name="round"/>, numbered from 1, until it returns no error. An error is
        /// why the list of files it fetched from looks old; after a pause the round asks for a new
        /// one, and the last round throws it.
        /// </summary>
        public async Task<T> InRoundsAsync<T>(
            Func<int, Task<(T Result, ToabaException Moved)>> round, CancellationToken cancellation)
        {
            for (var number = 1; ; number++)
            {
                var (result, moved) = await round(number);
                if (moved == null)
                    return result;
                if (number == Rounds)
                    throw moved;
                await api.WaitAsync(TimeSpan.FromSeconds(number), cancellation);
            }
        }

        /// <summary>
        /// Downloads the files. Returns null when they all match their hash, or why their list looks
        /// old: a file that doesn't match it or is gone means the list moved.
        /// </summary>
        /// <param name="done">The bytes of the files already on the device in part.</param>
        /// <param name="progress">Gets the bytes done and the bytes in all.</param>
        public async Task<ToabaException> FetchAsync(
            IReadOnlyList<StoredFile> files, long done, Action<long, long> progress, CancellationToken cancellation)
        {
            var total = files.Sum(file => file.SizeBytes);
            store.RequireSpace(total - done);
            var queue = new Queue<StoredFile>(files);
            ToabaException moved = null;
            Exception failure = null;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation);

            void Add(long bytes)
            {
                done += bytes;
                progress?.Invoke(done, total);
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
            await Task.WhenAll(Enumerable.Range(0, Math.Min(HashStore.ParallelDownloads, files.Count)).Select(_ => WorkAsync()));
            if (failure != null)
                ExceptionDispatchInfo.Capture(failure).Throw();
            return moved;
        }

        // Returns null when the file's bytes match its hash, or why its list looks old. The bytes
        // are stored under the hash they have, so a file of the list it moved to isn't downloaded twice.
        async Task<ToabaException> FetchFileAsync(StoredFile file, Action<long> add, CancellationToken cancellation)
        {
            // In the browser a download can't resume, so a part is only kept whole.
            if (!ApiClient.CanResume && !store.HasWholePart(file))
                store.ClearPart(file.Sha256);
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
                        await api.DownloadAsync(path(file), store.Part(file.Sha256), Report, token(), cancellation);
                    return await Threads.RunAsync(() => store.KeepAsync(file.Sha256)) == file.Sha256
                        ? null
                        : new ToabaException(ErrorCodes.HashMismatch, $"{file.Label()} doesn't match its SHA-256.");
                }
                catch (ToabaException error) when (attempt < Attempts && CanRetry(error))
                {
                    // A download that couldn't resume starts over.
                    if (!ApiClient.CanResume || error.Status == 200 || error.Status == 416)
                        store.ClearPart(file.Sha256);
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
    }
}
