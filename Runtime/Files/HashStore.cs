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
    // Files named by their SHA-256, shared by sets. A set's record lists the files it keeps.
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

        // The record of a download, which keeps its files from eviction.
        string Pending(string set) => Path.Combine(sets, set + ".pending.json");

        public bool Has(StoredFile file)
        {
            var stored = new FileInfo(Stored(file.Sha256));
            return stored.Exists && stored.Length == file.SizeBytes;
        }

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

        /// <summary>One file for each hash, and the bytes of them already downloaded in part.</summary>
        public Task<(List<StoredFile> Files, long PartBytes)> MissingAsync(IEnumerable<StoredFile> wanted) => Threads.Run(() =>
        {
            var missing = wanted.GroupBy(file => file.Sha256).Select(same => same.First()).Where(file => !Has(file)).ToList();
            return (missing, missing.Sum(PartLength));
        });

        /// <summary>Stores a part under the hash of its bytes, and returns that hash.</summary>
        public Task<string> KeepAsync(string sha256) => Threads.RunAsync(async () =>
        {
            var part = Part(sha256);
            var actual = await HashAsync(part);
            Replace(part, Stored(actual));
            return actual;
        });

        /// <summary>Needed because <see cref="Has"/> checks only the size.</summary>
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

        /// <summary>Also renews the set's <see cref="SetLifetime"/>. A record is null when missing or unreadable.</summary>
        public (T Current, T Pending) Open<T>(string set) where T : class
        {
            foreach (var record in new[] { Current(set), Pending(set) })
                if (File.Exists(record))
                    File.SetLastWriteTimeUtc(record, DateTime.UtcNow);
            return (Load<T>(set, pending: false), Load<T>(set, pending: true));
        }

        public Task<(T Current, T Pending)> OpenAsync<T>(string set) where T : class => Threads.Run(() => Open<T>(set));

        T Load<T>(string set, bool pending) where T : class =>
            Read<SetRecord<T>>(pending ? Pending(set) : Current(set)) is { } record && record.Files.All(StoredFile.IsSha256)
                ? record.Data
                : null;

        public Task SavePendingAsync<T>(string set, IEnumerable<string> hashes, T data) => Threads.Run(() =>
        {
            lock (recordLock)
                Write(Pending(set), hashes, data);
            Flush();
        });

        /// <summary>Makes a record the current one, drops the pending one and evicts unused files.</summary>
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

        /// <summary>Keeps a file from eviction until the game closes.</summary>
        public void Hold(string sha256) => held.Add(sha256);

        /// <summary>Keeps two downloads from writing the same part.</summary>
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
        /// Forgets the sets outside <paramref name="open"/>, or those past their <see cref="SetLifetime"/> when it is null,
        /// and deletes the files no set keeps.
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

        /// <summary>Runs one piece of work at a time, so the records don't change under it.</summary>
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

        /// <summary>Turns file errors into a ToabaException.</summary>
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

        // Windows can't delete a loaded bundle's file. A later eviction does.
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

        // The browser saves files only when the file system is synced.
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
