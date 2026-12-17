using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace Toaba.Editor
{
    /// <summary>The app's content buckets, and releasing a content build to one: upload its files, cut a release, move the tag.</summary>
    internal static class ContentPublish
    {
        internal const string Title = "Build & Release Content";
        internal const string Latest = "latest";
        internal const string PromotionOnly = "promotion_only";
        const int BatchFiles = 200;
        const long BatchBytes = 512L * 1024 * 1024;
        const int Concurrency = 8;
        const int Attempts = 3;
        static readonly TimeSpan Retry = TimeSpan.FromSeconds(2);
        static readonly Regex Slug = new Regex(@"^[a-z][a-z0-9]*(-[a-z0-9]+)*$");

        static string AppPath(string appId) => $"/v1/storage/apps/{Uri.EscapeDataString(appId)}";

        static string BucketsPath(string appId, string environment) =>
            $"{AppPath(appId)}/environments/{Uri.EscapeDataString(environment)}/buckets";

        public static Task<IReadOnlyList<Listed>> EnvironmentsAsync(EditorLogin login, string appId) =>
            login.ListAsync<Listed>(AppPath(appId) + "/environments");

        public static Task<IReadOnlyList<ContentBucket>> BucketsAsync(EditorLogin login, string appId, string environment) =>
            login.ListAsync<ContentBucket>(BucketsPath(appId, environment));

        public static bool IsTag(string tag) => tag.Length <= 63 && Slug.IsMatch(tag);

        /// <summary>
        /// Uploads the files of <paramref name="folder"/> that the bucket doesn't hold under
        /// <paramref name="bucketFolder"/>, keeping every file it holds, cuts a release when the bucket
        /// differs from its latest one, and points the tag at it. Answers what changed.
        /// </summary>
        public static async Task<string> PublishAsync(
            EditorLogin login, string appId, ContentTarget target, string folder, string bucketFolder, Action<string> step,
            CancellationToken cancellation)
        {
            var path = $"{BucketsPath(appId, target.Environment)}/{Uri.EscapeDataString(target.Bucket)}";
            var hashing = Task.Run(() => Scan(folder, bucketFolder, cancellation), cancellation);
            step($"Reading bucket {target.Environment}/{target.Bucket}");
            var bucket = await BucketAsync(login, path, target, cancellation);
            var remote = await login.ListAsync<BucketEntry>(
                $"{path}/entries?recursive=true&page_size=1000&prefix={Uri.EscapeDataString(bucketFolder + "/")}", cancellation);
            step("Hashing the files");
            var local = await hashing;
            if (local.Count == 0)
                throw new InvalidOperationException($"The Addressables build wrote no files to {folder}.");
            var uploads = Uploads(local, remote);
            if (Refused(bucket, uploads) is { } refused)
                throw new InvalidOperationException(refused);

            await UploadAsync(login, path, uploads, step, cancellation);

            step("Releasing");
            var cut = await ReleaseAsync(login, path, $"{target.Tag} {bucketFolder}", cancellation);
            var release = cut ?? bucket.Tags.FirstOrDefault(found => found.Id == Latest)?.Release
                          ?? throw new InvalidOperationException($"Bucket {target.Bucket} has no release to point tag {target.Tag} at.");
            var current = bucket.Tags.FirstOrDefault(found => found.Id == target.Tag);
            var moved = target.Tag == Latest ? cut != null : current?.Release.Id != release.Id;
            if (moved && target.Tag != Latest)
                await login.JsonAsync("PUT", $"{path}/tags/{Uri.EscapeDataString(target.Tag)}",
                    new TagMove { ReleaseId = release.Id, ExpectedRevision = current?.Revision }, cancellation);
            return Line(uploads.Count, target.Tag, release.ReleaseNum, moved);
        }

        static async Task<ContentBucket> BucketAsync(EditorLogin login, string path, ContentTarget target, CancellationToken cancellation)
        {
            try
            {
                return await login.GetAsync<ContentBucket>(path, cancellation);
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                throw new InvalidOperationException($"Environment {target.Environment} has no bucket {target.Bucket}.");
            }
        }

        internal static string PromotionOnlyLine(string bucketId) =>
            $"Bucket {bucketId} only takes promoted releases. Pick another bucket, or promote a release to it on the dashboard.";

        /// <summary>The folder's files, hashed, at their paths in the bucket; none when the folder is missing.</summary>
        internal static IReadOnlyList<LocalFile> Scan(string folder, string bucketFolder, CancellationToken cancellation = default) =>
            Directory.Exists(folder)
                ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
                    .AsParallel()
                    .WithCancellation(cancellation)
                    .Select(source => new LocalFile(
                        bucketFolder + "/" + Path.GetRelativePath(folder, source).Replace('\\', '/'), source, new FileInfo(source).Length,
                        Sha256(source), ContentType(source)))
                    .OrderBy(file => file.Path, StringComparer.Ordinal)
                    .ToList()
                : Array.Empty<LocalFile>();

        static string Sha256(string file)
        {
            using var stream = File.OpenRead(file);
            return Crypto.Hex(Crypto.Sha256(stream));
        }

        // As the CLI names the types of the files Addressables writes.
        static string ContentType(string file) =>
            Path.GetExtension(file).ToLowerInvariant() == ".json" ? "application/json" : "application/octet-stream";

        /// <summary>The files to upload: those the bucket doesn't hold, or holds with other content.</summary>
        internal static IReadOnlyList<LocalFile> Uploads(IReadOnlyList<LocalFile> local, IReadOnlyList<BucketEntry> remote)
        {
            var byPath = remote.Where(entry => entry.CurrentVersion != null).ToDictionary(entry => entry.Path, StringComparer.Ordinal);
            return local.Where(file => !(byPath.TryGetValue(file.Path, out var entry)
                                         && entry.CurrentVersion.Sha256 == file.Sha256 && entry.CurrentVersion.ContentType == file.ContentType))
                .ToList();
        }

        /// <summary>What the bucket's limits refuse of the files to upload, or null when they take them all.</summary>
        internal static string Refused(ContentBucket bucket, IReadOnlyList<LocalFile> uploads)
        {
            var refused = uploads.Where(file => !(Fits(bucket, file.Size) && Allows(bucket.AllowedContentTypes, file.ContentType))).ToList();
            return refused.Count == 0
                ? null
                : $"The limits of bucket {bucket.Id} refuse {Files(refused.Count)}, so nothing was uploaded:\n"
                  + string.Join("\n", refused.Take(10).Select(file => Fits(bucket, file.Size)
                      ? $"{file.Path}: {file.ContentType} isn't a type it takes"
                      : $"{file.Path}: {EditorUtility.FormatBytes(file.Size)}, over {EditorUtility.FormatBytes(bucket.MaxFileSizeBytes.Value)}"))
                  + (refused.Count > 10 ? $"\n… and {refused.Count - 10} more" : "");
        }

        static bool Fits(ContentBucket bucket, long size) => bucket.MaxFileSizeBytes is not { } max || size <= max;

        static bool Allows(IReadOnlyList<string> allowed, string contentType) =>
            allowed == null || allowed.Contains(contentType) || allowed.Contains(contentType.Split('/')[0] + "/*");

        // The catalog goes after the bundles it lists, and its hash, which games check for an update, last.
        static int Order(LocalFile file) =>
            !Path.GetFileName(file.Path).StartsWith("catalog_", StringComparison.Ordinal) ? 0
            : Path.GetExtension(file.Path) == ".hash" ? 2
            : 1;

        static async Task UploadAsync(EditorLogin login, string path, IReadOnlyList<LocalFile> uploads, Action<string> step, CancellationToken cancellation)
        {
            var sent = 0;
            var total = $"{Files(uploads.Count)}, {EditorUtility.FormatBytes(uploads.Sum(file => file.Size))}";
            foreach (var batch in uploads.GroupBy(Order).OrderBy(group => group.Key).SelectMany(group => Batches(group.ToList())))
            {
                step($"Uploading {sent} of {total}");
                var puts = (await PrepareAsync(login, path, batch, cancellation))
                    .Zip(batch, (prepared, file) => (prepared.Upload, File: file))
                    .Where(put => put.Upload != null)
                    .ToList();
                try
                {
                    using var slots = new SemaphoreSlim(Concurrency);
                    await Task.WhenAll(puts.Select(async put =>
                    {
                        await slots.WaitAsync(cancellation);
                        try
                        {
                            await PutAsync(login, put.Upload, put.File, cancellation);
                        }
                        finally
                        {
                            slots.Release();
                        }
                        step($"Uploading {Interlocked.Increment(ref sent)} of {total}");
                    }));
                }
                catch
                {
                    await CancelAsync(login, path, puts.Select(put => put.Upload.Token));
                    throw;
                }
                sent += batch.Count - puts.Count;
                await CompleteAsync(login, path, puts.Select(put => put.Upload.Token), cancellation);
            }
        }

        /// <summary>The files in batches of at most 200 files and 512 MB, a bigger file alone in its batch.</summary>
        internal static IEnumerable<IReadOnlyList<LocalFile>> Batches(IReadOnlyList<LocalFile> files, int most = BatchFiles, long bytes = BatchBytes)
        {
            var total = 0L;
            var sums = files.Select(file => total += file.Size).Prepend(0L).ToArray();
            return Ranges(sums, most, bytes, 0)
                .Select(range => (IReadOnlyList<LocalFile>)Enumerable.Range(range.Start, range.End - range.Start).Select(index => files[index]).ToList());
        }

        // From each start, the most files that fit, sums[i] being the bytes of the first i files.
        static IEnumerable<(int Start, int End)> Ranges(long[] sums, int most, long bytes, int start)
        {
            var count = sums.Length - 1;
            if (start >= count)
                return Enumerable.Empty<(int, int)>();
            var end = Enumerable.Range(start + 1, Math.Min(most, count - start))
                .TakeWhile(index => sums[index] - sums[start] <= bytes)
                .DefaultIfEmpty(start + 1)
                .Last();
            return Ranges(sums, most, bytes, end).Prepend((start, end));
        }

        static async Task<List<Prepared>> PrepareAsync(EditorLogin login, string path, IReadOnlyList<LocalFile> batch, CancellationToken cancellation)
        {
            try
            {
                return (await login.JsonAsync("POST", path + "/uploads/prepare", new
                {
                    Items = batch.Select(file => new { file.Path, file.Sha256, SizeBytes = file.Size, file.ContentType }),
                }, cancellation)).Data<List<Prepared>>();
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.ValidationFailed && Refusal(error.FieldErrors, batch) is { } refusal)
            {
                throw new InvalidOperationException(refusal);
            }
        }

        /// <summary>
        /// The files over the org's file size limit, when that's why Toaba refused a batch. It names
        /// them by their place in the batch, as items.3.size_bytes, with a message such as "must be
        /// at most 536870912 bytes, the organization's file size limit".
        /// </summary>
        internal static string Refusal(IReadOnlyDictionary<string, IReadOnlyList<string>> fields, IReadOnlyList<LocalFile> batch)
        {
            var refused = fields
                .Select(field => (Match: Regex.Match(field.Key, @"^items\.(\d+)\.size_bytes$"), Messages: field.Value))
                .Where(field => field.Match.Success && int.Parse(field.Match.Groups[1].Value) < batch.Count)
                .Select(field => (File: batch[int.Parse(field.Match.Groups[1].Value)], Limit: Regex.Match(field.Messages.FirstOrDefault() ?? "", @"\d+").Value))
                .ToList();
            return refused.Count == 0
                ? null
                : $"Toaba refused {string.Join(", ", refused.Select(field => $"{field.File.Path} ({EditorUtility.FormatBytes(field.File.Size)})"))}: "
                  + $"over the org's {EditorUtility.FormatBytes(long.Parse(refused[0].Limit))} file size limit.";
        }

        // Storage refusing a file, such as an expired upload URL, is final.
        static bool Transient(ToabaException error) =>
            FileFetch.CanRetry(error) && error.Status is not (>= 400 and < 500 and not (408 or 429));

        static async Task PutAsync(EditorLogin login, Upload upload, LocalFile file, CancellationToken cancellation, int attempt = 1)
        {
            try
            {
                await PutOnceAsync(upload, file, cancellation);
            }
            catch (ToabaException error) when (attempt < Attempts && Transient(error))
            {
                await login.WaitAsync(Retry, cancellation);
                await PutAsync(login, upload, file, cancellation, attempt + 1);
            }
        }

        // A 412 means the object is there already, from an earlier try, which completing settles.
        static Task<int> PutOnceAsync(Upload upload, LocalFile file, CancellationToken cancellation) =>
            EditorLoop.RunAsync(async () =>
            {
                using var web = new UnityWebRequest(upload.Url, "PUT", new DownloadHandlerBuffer(), new UploadHandlerFile(file.Source));
                foreach (var header in upload.Headers)
                    web.SetRequestHeader(header.Key, header.Value);
                using (cancellation.Register(web.Abort))
                    await web.SendWebRequest();
                cancellation.ThrowIfCancellationRequested();
                var status = (int)web.responseCode;
                if (web.result == UnityWebRequest.Result.ConnectionError)
                    throw new ToabaException(ErrorCodes.NetworkError, $"Couldn't upload {file.Path}: {web.error}");
                if (status is not (>= 200 and < 300 or 412))
                    throw new ToabaException(ErrorCodes.UnexpectedResponse, $"Couldn't upload {file.Path}: the storage answered {status}.", status);
                return status;
            });

        static async Task CompleteAsync(EditorLogin login, string path, IEnumerable<string> tokens, CancellationToken cancellation)
        {
            var failed = (await login.JsonAsync("POST", path + "/uploads/complete", new { Items = tokens.Select(token => new { Token = token }) }, cancellation))
                .Data<List<Completed>>()
                .Where(completed => completed.Status != "committed")
                .Select(completed => completed.Status == "conflict"
                    ? $"{completed.Path} (changed in the bucket meanwhile)"
                    : $"{completed.Path} ({completed.Status})")
                .ToList();
            if (failed.Count > 0)
                throw new InvalidOperationException($"Toaba didn't take {Files(failed.Count)}. Release again.\n{string.Join(", ", failed)}");
        }

        // Best effort: uploads not cancelled expire by themselves.
        static async Task CancelAsync(EditorLogin login, string path, IEnumerable<string> tokens)
        {
            try
            {
                await login.JsonAsync("POST", path + "/uploads/cancel", new { Items = tokens.Select(token => new { Token = token }) });
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
            }
        }

        // The release takes whatever the bucket holds unreleased; null when it matches its latest release.
        static async Task<ReleaseRef> ReleaseAsync(EditorLogin login, string path, string name, CancellationToken cancellation)
        {
            var unreleased = (await login.JsonAsync("GET", path + "/compare?page_size=1", null, cancellation)).Body<DiffPage>().Summary;
            return unreleased.Added + unreleased.Changed + unreleased.Removed == 0
                ? null
                : (await login.JsonAsync("POST", path + "/releases", new { Name = name }, cancellation)).Data<ReleaseRef>();
        }

        internal static string Line(int uploaded, string tag, long release, bool moved) =>
            $"{(uploaded == 0 ? "No file changed" : $"{Files(uploaded)} uploaded")}; tag {tag} {(moved ? "serves" : "already serves")} release {release}.";

        static string Files(int count) => count == 1 ? "1 file" : $"{count} files";

        internal static string Explain(Exception error) => (error as ToabaException)?.Code switch
        {
            null => error.Message,
            ErrorCodes.StorageUnavailable or ErrorCodes.StorageNotReady or ErrorCodes.LimitsUnknown =>
                "Toaba's storage isn't taking files right now. Release again shortly.",
            _ => EditorJob.Explain(error, "release the app's content", "release the content"),
        };

        sealed class Prepared
        {
            public Upload Upload { get; set; }
        }

        sealed class Upload
        {
            public string Token { get; set; }
            public string Url { get; set; }
            public Dictionary<string, string> Headers { get; set; }
        }

        sealed class Completed
        {
            public string Path { get; set; }
            public string Status { get; set; }
        }

        sealed class TagMove
        {
            public string ReleaseId;

            [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Include)]
            public long? ExpectedRevision;
        }

        sealed class DiffPage
        {
            public DiffSummary Summary { get; set; }
        }

        sealed class DiffSummary
        {
            public long Added { get; set; }
            public long Changed { get; set; }
            public long Removed { get; set; }
        }
    }

    /// <summary>Where the active Addressables profile releases to and loads from.</summary>
    internal readonly struct ContentTarget
    {
        public readonly string Environment;
        public readonly string Bucket;
        public readonly string Tag;

        public ContentTarget(string environment, string bucket, string tag)
        {
            Environment = environment;
            Bucket = bucket;
            Tag = tag;
        }
    }

    internal sealed class ContentBucket
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string WriteAccess { get; set; }
        public long? MaxFileSizeBytes { get; set; }
        public List<string> AllowedContentTypes { get; set; }
        public List<ContentTag> Tags { get; set; } = new List<ContentTag>();
    }

    internal sealed class ContentTag
    {
        public string Id { get; set; }
        public ReleaseRef Release { get; set; }
        public long Revision { get; set; }
        public DateTimeOffset UpdateTime { get; set; }
    }

    internal sealed class ReleaseRef
    {
        public string Id { get; set; }
        public long ReleaseNum { get; set; }
    }

    internal sealed class BucketEntry
    {
        public string Path { get; set; }
        public FileVersion CurrentVersion { get; set; }
    }

    internal sealed class FileVersion
    {
        public string Sha256 { get; set; }
        public string ContentType { get; set; }
    }

    internal sealed class LocalFile
    {
        public readonly string Path;
        public readonly string Source;
        public readonly long Size;
        public readonly string Sha256;
        public readonly string ContentType;

        public LocalFile(string path, string source, long size, string sha256, string contentType)
        {
            Path = path;
            Source = source;
            Size = size;
            Sha256 = sha256;
            ContentType = contentType;
        }
    }
}
