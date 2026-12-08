using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;

namespace Toaba
{
    // Downloads files named by their SHA-256 into a store, a few at a time, retrying failures that can pass.
    internal static class FileFetch
    {
        /// <summary>How many times a caller asks for a newer manifest when a file shows its manifest is old.</summary>
        public const int Rounds = 3;

        const int Attempts = 4;

        /// <summary>
        /// Downloads the files. Returns null when they all match the manifest, or why the manifest
        /// looks old: a file that doesn't match it or is gone means it moved.
        /// </summary>
        /// <param name="done">The bytes of the files already on the device in part.</param>
        /// <param name="path">The API path a file is downloaded from.</param>
        public static async Task<ToabaException> FetchAsync(
            ApiClient api,
            ContentStore store,
            List<ManifestEntry> files,
            long done,
            Func<ManifestEntry, string> path,
            Func<string> token,
            IProgress<ContentProgress> progress,
            CancellationToken cancellation)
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
                        var stale = await store.OneAtATime(
                            file.Sha256, () => FetchFileAsync(api, store, file, path(file), token, Add, stop.Token));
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
        // The bytes are stored under the hash they have, so a file of the manifest it moved to
        // isn't downloaded twice.
        static async Task<ToabaException> FetchFileAsync(
            ApiClient api,
            ContentStore store,
            ManifestEntry file,
            string path,
            Func<string> token,
            Action<long> add,
            CancellationToken cancellation)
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
                        await api.DownloadAsync(path, store.Part(file.Sha256), Report, token(), cancellation);
                    return await Threads.Run(() => store.Keep(file.Sha256)) == file.Sha256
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
    }
}
