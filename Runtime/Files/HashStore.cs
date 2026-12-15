using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Toaba.Http;
using UnityEngine.Scripting;

namespace Toaba
{
    // Files named by their SHA-256, so sets share them, and each set's records: the hashes it
    // keeps and its owner's data. A file downloaded in part ends in ".part".
    internal sealed class HashStore
    {
        public const int ParallelDownloads = 8;
        const int RecordFormat = 1;
        const long LowSpace = 1024 * 1024;
        const int HashSlice = 1024 * 1024;
        static readonly TimeSpan SetLifetime = TimeSpan.FromDays(150);

        readonly string files;
        readonly string sets;
        readonly Func<string, long?> freeSpace;
        readonly SemaphoreSlim turn = new SemaphoreSlim(1, 1);
        readonly SemaphoreSlim singleFiles = new SemaphoreSlim(ParallelDownloads);
        readonly Dictionary<string, Task> downloading = new Dictionary<string, Task>();
        readonly HashSet<string> held = new HashSet<string>(); // touched on the main thread only
        readonly object recordLock = new object();

        public HashStore(string folder, Func<string, long?> freeSpace)
        {
            files = Path.Combine(folder, "files");
            sets = Path.Combine(folder, "sets");
            this.freeSpace = freeSpace;
        }

        public string Stored(string sha256) => Path.Combine(files, sha256);

        public string Part(string sha256) => Stored(sha256) + ".part";

        string Current(string set) => Path.Combine(sets, set + ".json");

        // The newest record a set is downloading for, which keeps its files from eviction.
        string Pending(string set) => Path.Combine(sets, set + ".pending.json");

        public bool Has(StoredFile file)
        {
            var stored = new FileInfo(Stored(file.Sha256));
            return stored.Exists && stored.Length == file.SizeBytes;
        }

        /// <summary>The bytes of the file that a download left, to resume after.</summary>
        public long PartLength(StoredFile file)
        {
            var part = new FileInfo(Part(file.Sha256));
            return part.Exists ? Math.Min(part.Length, file.SizeBytes) : 0;
        }

        public bool HasWholePart(StoredFile file)
        {
            var part = new FileInfo(Part(file.Sha256));
            return part.Exists && part.Length >= file.SizeBytes;
        }

        public void ClearPart(string sha256) => File.Delete(Part(sha256));

        /// <summary>The files to download, one for each hash, and the bytes of them already here.</summary>
        public Task<(List<StoredFile> Files, long PartBytes)> MissingAsync(IEnumerable<StoredFile> wanted) => Threads.Run(() =>
        {
            var missing = wanted.GroupBy(file => file.Sha256).Select(same => same.First()).Where(file => !Has(file)).ToList();
            return (missing, missing.Sum(PartLength));
        });

        /// <summary>Stores a downloaded part under the hash its bytes have, and returns that hash.</summary>
        public Task<string> KeepAsync(string sha256) => Threads.RunAsync(async () =>
        {
            var part = Part(sha256);
            var actual = await HashAsync(part);
            Replace(part, Stored(actual));
            return actual;
        });

        /// <summary>
        /// Deletes the stored files whose bytes don't have their hash. A file is checked by its
        /// size alone before a download, so a damaged one would otherwise be kept for good.
        /// </summary>
        public Task DeleteDamagedAsync(IEnumerable<string> hashes) => Threads.RunAsync(async () =>
        {
            foreach (var sha256 in hashes.Distinct())
            {
                var stored = Stored(sha256);
                if (File.Exists(stored) && await HashAsync(stored) != sha256)
                    TryDelete(stored);
            }
            Flush();
        });

        /// <summary>
        /// Marks a set as opened now, which keeps it for <see cref="SetLifetime"/>, and returns the data
        /// of its current and pending records; null for a record that's missing or unreadable.
        /// </summary>
        public (T Current, T Pending) Open<T>(string set) where T : class
        {
            foreach (var record in new[] { Current(set), Pending(set) })
                if (File.Exists(record))
                    File.SetLastWriteTimeUtc(record, DateTime.UtcNow);
            return (Load<T>(set, pending: false), Load<T>(set, pending: true));
        }

        /// <inheritdoc cref="Open{T}"/>
        public Task<(T Current, T Pending)> OpenAsync<T>(string set) where T : class => Threads.Run(() => Open<T>(set));

        T Load<T>(string set, bool pending) where T : class =>
            Read<SetRecord<T>>(pending ? Pending(set) : Current(set)) is { } record && record.Files.All(StoredFile.IsSha256)
                ? record.Data
                : null;

        /// <summary>Saves the record of a download, whose files it keeps from eviction.</summary>
        public Task SavePendingAsync<T>(string set, IEnumerable<string> hashes, T data) => Threads.Run(() =>
        {
            lock (recordLock)
                Write(Pending(set), hashes, data);
            Flush();
        });

        /// <summary>
        /// Makes a record the set's current one, in place of the pending one, then deletes the files
        /// no set's record keeps.
        /// </summary>
        public async Task SwitchAsync<T>(string set, IEnumerable<string> hashes, T data)
        {
            await Threads.Run(() =>
            {
                lock (recordLock)
                {
                    Write(Pending(set), hashes, data);
                    Replace(Pending(set), Current(set));
                }
            });
            await EvictAsync();
        }

        public Task DropPendingAsync(string set) => Threads.Run(() =>
        {
            lock (recordLock)
                File.Delete(Pending(set));
            Flush();
        });

        public Task ForgetAsync(string set) => Threads.Run(() =>
        {
            lock (recordLock)
            {
                File.Delete(Current(set));
                File.Delete(Pending(set));
            }
            Flush();
        });

        /// <summary>Keeps a file from eviction until the game closes, whatever the records say.</summary>
        public void Hold(string sha256) => held.Add(sha256);

        /// <summary>
        /// Runs a download of a file once no other download of it is running, so two downloads
        /// never write the same part.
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

        /// <summary>
        /// Forgets the sets not in <paramref name="open"/> or, without it, those not opened for
        /// <see cref="SetLifetime"/>, then deletes every file no set's record keeps.
        /// </summary>
        public Task EvictAsync(ICollection<string> open = null)
        {
            var heldNow = new HashSet<string>(held);
            return Threads.Run(() =>
            {
                var used = new HashSet<string>();
                lock (recordLock)
                    foreach (var record in Directory.GetFiles(sets))
                    {
                        var name = Path.GetFileName(record);
                        var kept = open?.Contains(name.Substring(0, name.IndexOf('.')))
                            ?? File.GetLastWriteTimeUtc(record) > DateTime.UtcNow - SetLifetime;
                        if (!kept)
                            File.Delete(record);
                        else if (Read<SetFiles>(record) is { } saved)
                            used.UnionWith(saved.Files);
                    }
                foreach (var file in Directory.GetFiles(files))
                {
                    var sha256 = Path.GetFileNameWithoutExtension(file);
                    if (!used.Contains(sha256) && !heldNow.Contains(sha256))
                        TryDelete(file);
                }
                Flush();
            });
        }

        public void RequireSpace(long bytes)
        {
            if (freeSpace(files) is { } free && free < bytes)
                throw new ToabaException(
                    ErrorCodes.DiskFull, $"The download needs {bytes} bytes and the device has {free} free.");
        }

        /// <summary>
        /// Runs <paramref name="work"/> once the store's other turns are done, so none of them
        /// changes its records meanwhile.
        /// </summary>
        public async Task<T> InTurn<T>(Func<Task<T>> work, CancellationToken cancellation)
        {
            await turn.WaitAsync(cancellation);
            try
            {
                return await Guarded(() =>
                {
                    CreateFolders();
                    return work();
                });
            }
            finally
            {
                turn.Release();
            }
        }

        public Task InTurn(Func<Task> work, CancellationToken cancellation) => InTurn(async () =>
        {
            await work();
            return true;
        }, cancellation);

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

        // In the browser the hash is taken in slices, a frame apart.
        static async Task<string> HashAsync(string file)
        {
            using var stream = File.OpenRead(file);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[64 * 1024];
            var sliced = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                hash.AppendData(buffer, 0, read);
                if ((sliced += read) < HashSlice)
                    continue;
                sliced = 0;
                await Threads.Pause();
            }
            return Crypto.Hex(hash.GetHashAndReset());
        }

        static void Write<T>(string file, IEnumerable<string> hashes, T data) =>
            File.WriteAllText(file, Json.Serialize(new SetRecord<T> { Format = RecordFormat, Files = hashes.ToArray(), Data = data }));

        // A record of this format, or null.
        static T Read<T>(string file) where T : SetFiles
        {
            try
            {
                var record = File.Exists(file) ? Json.Deserialize<T>(File.ReadAllText(file)) : null;
                return record?.Format == RecordFormat && record.Files != null ? record : null;
            }
            catch (Exception error) when (error is IOException || error is JsonException || error is UnauthorizedAccessException)
            {
                return null;
            }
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

        // In the browser, files reach IndexedDB once the file system is synced.
        static void Flush()
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            ToabaFlushFiles();
#endif
        }

#if !UNITY_EDITOR && UNITY_WEBGL
        [DllImport("__Internal")]
        static extern void ToabaFlushFiles();
#endif

        [Preserve]
        class SetFiles
        {
            public int Format;
            public string[] Files;
        }

        [Preserve]
        sealed class SetRecord<T> : SetFiles
        {
            public T Data;
        }
    }
}
