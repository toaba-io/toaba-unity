using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace Toaba
{
    // The content on the device: files named by their SHA-256, so sets share them, and each
    // set's manifests. A file downloaded in part ends in ".part".
    internal sealed class ContentStore
    {
        public const int ParallelDownloads = 8;
        const long LowSpace = 1024 * 1024;
        static readonly TimeSpan SetLifetime = TimeSpan.FromDays(150);

        readonly string files;
        readonly string sets;
        readonly Func<string, long?> freeSpace;
        readonly SemaphoreSlim turn = new SemaphoreSlim(1, 1);
        readonly SemaphoreSlim singleFiles = new SemaphoreSlim(ParallelDownloads);
        readonly Dictionary<string, Task> downloading = new Dictionary<string, Task>();
        readonly HashSet<string> held = new HashSet<string>();
        readonly object manifestLock = new object();

        public ContentStore(string folder, Func<string, long?> freeSpace)
        {
            files = Path.Combine(folder, "files");
            sets = Path.Combine(folder, "sets");
            this.freeSpace = freeSpace;
        }

        /// <summary>Content is downloaded to files, which a game in the browser keeps in memory.</summary>
        public static void RequireFiles()
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            throw new NotSupportedException(
                "Content isn't downloaded in the browser, where files are held in memory. Load it from ContentSet.GetUrl.");
#endif
        }

        public string Stored(string sha256) => Path.Combine(files, sha256);

        public string Part(string sha256) => Stored(sha256) + ".part";

        /// <summary>The manifest <see cref="ContentSet.TryGetLocalPath"/> answers from.</summary>
        public string Current(string set) => Path.Combine(sets, set + ".json");

        /// <summary>The newest manifest the set is downloading from, which keeps its files from eviction.</summary>
        public string Pending(string set) => Path.Combine(sets, set + ".pending.json");

        public bool Has(ManifestEntry entry)
        {
            var file = new FileInfo(Stored(entry.Sha256));
            return file.Exists && file.Length == entry.SizeBytes;
        }

        /// <summary>The bytes of the entry's file that a download left, to resume after.</summary>
        public long PartLength(ManifestEntry entry)
        {
            var part = new FileInfo(Part(entry.Sha256));
            return part.Exists ? Math.Min(part.Length, entry.SizeBytes) : 0;
        }

        public bool HasWholePart(ManifestEntry entry)
        {
            var part = new FileInfo(Part(entry.Sha256));
            return part.Exists && part.Length >= entry.SizeBytes;
        }

        /// <summary>The entries to download, one for each file, and the bytes of them already here.</summary>
        public (List<ManifestEntry> Files, long PartBytes) Missing(IEnumerable<ManifestEntry> entries)
        {
            var missing = entries.GroupBy(entry => entry.Sha256).Select(same => same.First()).Where(entry => !Has(entry)).ToList();
            return (missing, missing.Sum(PartLength));
        }

        /// <summary>Stores a downloaded part under the hash its bytes have, and returns that hash.</summary>
        public string Keep(string sha256)
        {
            var part = Part(sha256);
            string actual;
            using (var stream = File.OpenRead(part))
            using (var hash = SHA256.Create())
                actual = Crypto.Hex(hash.ComputeHash(stream));
            Replace(part, Stored(actual));
            return actual;
        }

        /// <summary>Marks a set as opened now, which keeps it for <see cref="SetLifetime"/>.</summary>
        public void Open(string set)
        {
            foreach (var manifest in new[] { Current(set), Pending(set) })
                if (File.Exists(manifest))
                    File.SetLastWriteTimeUtc(manifest, DateTime.UtcNow);
        }

        public void SavePending(string set, Manifest manifest)
        {
            lock (manifestLock)
                manifest.Save(Pending(set));
        }

        /// <summary>Makes a manifest the set's current one, in place of the pending one.</summary>
        public void Switch(string set, Manifest manifest)
        {
            lock (manifestLock)
            {
                SavePending(set, manifest);
                Replace(Pending(set), Current(set));
            }
        }

        /// <summary>Deletes the set's pending manifest, keeping its current one.</summary>
        public void DropPending(string set)
        {
            lock (manifestLock)
                File.Delete(Pending(set));
        }

        /// <summary>Keeps a file from eviction until the game closes, whatever the manifests say.</summary>
        public void Hold(string sha256)
        {
            lock (held)
                held.Add(sha256);
        }

        /// <summary>
        /// Runs a download of a file once no other download of it is running, so a set's download
        /// and a single file's never write the same part.
        /// </summary>
        public async Task<T> OneAtATime<T>(string sha256, Func<Task<T>> download)
        {
            while (downloading.TryGetValue(sha256, out var other))
                await Task.WhenAny(other);
            var mine = download();
            downloading[sha256] = mine;
            try
            {
                return await mine;
            }
            finally
            {
                downloading.Remove(sha256);
            }
        }

        public void Forget(string set)
        {
            lock (manifestLock)
            {
                File.Delete(Current(set));
                File.Delete(Pending(set));
            }
        }

        /// <summary>
        /// Forgets the sets not in <paramref name="open"/> or, without it, those not opened for
        /// <see cref="SetLifetime"/>, then deletes every file no set's manifest refers to.
        /// </summary>
        public void Evict(ICollection<string> open = null)
        {
            var used = new HashSet<string>();
            lock (manifestLock)
                foreach (var manifest in Directory.GetFiles(sets))
                {
                    var name = Path.GetFileName(manifest);
                    var kept = open?.Contains(name.Substring(0, name.IndexOf('.')))
                        ?? File.GetLastWriteTimeUtc(manifest) > DateTime.UtcNow - SetLifetime;
                    if (!kept)
                        File.Delete(manifest);
                    else if (Manifest.Load(manifest) is { } loaded)
                        used.UnionWith(loaded.Entries.Select(entry => entry.Sha256));
                }
            foreach (var file in Directory.GetFiles(files))
            {
                var sha256 = Path.GetFileNameWithoutExtension(file);
                if (used.Contains(sha256))
                    continue;
                lock (held)
                    if (!held.Contains(sha256))
                        TryDelete(file);
            }
        }

        public void RequireSpace(long bytes)
        {
            if (freeSpace(files) is { } free && free < bytes)
                throw new ToabaException(
                    ErrorCodes.DiskFull, $"The download needs {bytes} bytes and the device has {free} free.");
        }

        /// <summary>
        /// Runs <paramref name="work"/> once the store's other downloads and removals are done, so
        /// none of them changes its files meanwhile.
        /// </summary>
        public async Task InTurn(Func<Task> work, CancellationToken cancellation)
        {
            await turn.WaitAsync(cancellation);
            try
            {
                await Guarded(async () =>
                {
                    CreateFolders();
                    await work();
                    return true;
                });
            }
            finally
            {
                turn.Release();
            }
        }

        /// <summary>Runs a single file's download, at most <see cref="ParallelDownloads"/> of them at once.</summary>
        public async Task<T> FewAtATime<T>(Func<Task<T>> download, CancellationToken cancellation)
        {
            await singleFiles.WaitAsync(cancellation);
            try
            {
                return await download();
            }
            finally
            {
                singleFiles.Release();
            }
        }

        /// <summary>Runs <paramref name="work"/> and reports a file error as Toaba's.</summary>
        public async Task<T> Guarded<T>(Func<Task<T>> work)
        {
            try
            {
                return await work();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
                // The download handler's write errors carry no code, so a nearly full disk counts.
                var full = Disk.IsFull(error) || freeSpace(files) < LowSpace;
                throw new ToabaException(full ? ErrorCodes.DiskFull : ErrorCodes.StorageError, error.Message);
            }
        }

        public void CreateFolders()
        {
            Directory.CreateDirectory(files);
            Directory.CreateDirectory(sets);
        }

        // A file in use can't be deleted, as a loaded bundle's can't on Windows. A later eviction deletes it.
        static void TryDelete(string file)
        {
            try
            {
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
            {
            }
        }

        static void Replace(string from, string to)
        {
            File.Delete(to);
            File.Move(from, to);
        }
    }
}
