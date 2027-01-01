using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;

namespace Toaba
{
    // Downloads files into a store, a few at a time, with retries.
    internal sealed class FileFetch
    {
        const int Rounds = 3;
        const int Attempts = 4;

        readonly ApiClient api;
        readonly HashStore store;
        readonly Func<StoredFile, string> path;
        readonly Func<string> token;

        public FileFetch(ApiClient api, HashStore store, Func<StoredFile, string> path, Func<string> token = null)
        {
            this.api = api;
            this.store = store;
            this.path = path;
            this.token = token ?? (() => null);
        }

        /// <summary>Repeats the round, which asks for the file list again, while it reports that the list moved on.</summary>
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

        /// <summary>Returns null when all files match their hash, or an error when the list moved on.</summary>
        /// <param name="done">The bytes already downloaded in part.</param>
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

        // Stores the bytes under the hash they have, so a file of the newer list isn't downloaded twice.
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
                    return await store.KeepAsync(file.Sha256) == file.Sha256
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

        // Other errors with a code of Toaba's, such as not_found, are final.
        internal static bool CanRetry(ToabaException error) =>
            error.Code == ErrorCodes.NetworkError || error.Code == ErrorCodes.UnexpectedResponse
            || error.Status == 408 || error.Status == 429 || error.Status >= 500;
    }
}
