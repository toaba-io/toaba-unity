using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    // The game data a bookmark serves, kept on the device. A newer deploy is downloaded whole in
    // the background and kept as pending until the next launch or ApplyAsync.
    internal sealed class GameDataService
    {
        public const string DefaultBookmark = "production";

        readonly ApiClient api;
        readonly ContentStore store;
        readonly string bookmarkPath;
        readonly string filesPath;
        readonly string key;
        readonly string gameVersion;
        readonly Action<string> log;
        GameDataRecord current; // the one the snapshot was read from
        GameDataRecord pending; // a complete download
        volatile GameDataSnapshot snapshot;
        Task loading;
        Task checking;
        string minimum; // the bookmark's minimum version when this build is below it

        public string Bookmark { get; }

        public bool IsLoaded => snapshot != null;

        public bool HasUpdate => pending != null;

        public event Action UpdateDownloaded;

        internal GameDataSnapshot Snapshot => snapshot
            ?? throw new InvalidOperationException("The game data isn't loaded: await Toaba.GameData.LoadAsync() first.");

        /// <param name="log">Where warnings about reads go; Debug.LogWarning by default.</param>
        internal GameDataService(
            string appId,
            ApiClient api,
            string bookmark,
            string folder = null,
            string gameVersion = null,
            Action<string> log = null,
            Func<string, long?> freeSpace = null)
        {
            Bookmark = string.IsNullOrWhiteSpace(bookmark) ? DefaultBookmark : bookmark.Trim();
            var app = Uri.EscapeDataString(appId);
            bookmarkPath = $"/v1/game_data/apps/{app}/bookmarks/{Uri.EscapeDataString(Bookmark)}";
            filesPath = $"/v1/game_data/apps/{app}/files/";
            key = Crypto.Hex(Crypto.Sha256(bookmarkPath));
            this.api = api;
            store = new ContentStore(
                folder ?? Path.Combine(Application.persistentDataPath, "Toaba", "GameData", appId),
                freeSpace ?? Disk.FreeSpace);
            this.gameVersion = gameVersion ?? Application.version;
            this.log = log ?? Debug.LogWarning;
            if (Application.isPlaying)
                AppLifecycle.Create().Resumed += () =>
                {
                    if (IsLoaded)
                        CheckInBackground();
                };
        }

        /// <summary>
        /// Loads the game data on the device, first moving to a deploy downloaded in full on an
        /// earlier launch, then checks for a newer deploy in the background. With no game data on
        /// the device, it waits for the whole deploy the bookmark serves.
        /// </summary>
        public async Awaitable LoadAsync(CancellationToken cancellation = default)
        {
            if (loading == null || loading.IsFaulted || loading.IsCanceled)
                loading = LoadOnceAsync();
            await SharedTask.Wait(loading, cancellation);
        }

        /// <summary>
        /// Moves to the deploy downloaded in the background, if there is one, and returns whether
        /// it did. Call it at a moment the game chooses, such as between matches.
        /// </summary>
        public async Awaitable<bool> ApplyAsync(CancellationToken cancellation = default)
        {
            _ = Snapshot;
            return await ApplyPendingAsync(cancellation);
        }

        /// <summary>Asks for the bookmark and downloads a newer deploy as pending.</summary>
        internal async Task CheckAsync(CancellationToken cancellation = default)
        {
            if (checking == null || checking.IsCompleted)
                checking = CheckOnceAsync();
            await SharedTask.Wait(checking, cancellation);
        }

        async Task LoadOnceAsync()
        {
            if (await RestoreAsync())
            {
                CheckInBackground();
                return;
            }
            try
            {
                await CheckAsync();
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NetworkError)
            {
                throw new ToabaException(error.Code, "The device has no game data yet and couldn't download it. " + error.Message);
            }
            if (!await ApplyPendingAsync(CancellationToken.None))
                throw minimum != null
                    ? new ToabaException(ErrorCodes.UpdateRequired,
                        $"The game data needs version {minimum} of the game or later, and the device has none yet. Update the game.")
                    : GameDataManifest.Unreadable();
        }

        // Reads the deploy on the device, after moving to a complete pending one.
        async Task<bool> RestoreAsync()
        {
            var restored = false;
            await store.InTurn(async () =>
            {
                var (record, read, switched) = await Threads.Run(() => Restore());
                if (switched)
                    Persist();
                if (read == null)
                    return;
                current = record;
                snapshot = read;
                restored = true;
            }, CancellationToken.None);
            return restored;
        }

        (GameDataRecord, GameDataSnapshot, bool) Restore()
        {
            store.Open(key);
            var saved = Manifest.Load<GameDataRecord>(store.Pending(key));
            if (saved != null)
            {
                var read = store.Missing(saved.Entries).Files.Count == 0 ? TryRead(saved) : null;
                if (read != null)
                {
                    store.Switch(key, saved);
                    store.Evict();
                    return (saved, read, true);
                }
                store.DropPending(key);
            }
            saved = Manifest.Load<GameDataRecord>(store.Current(key));
            var restored = saved == null ? null : TryRead(saved);
            if (saved != null && restored == null)
                store.Forget(key);
            return (saved, restored, false);
        }

        GameDataSnapshot TryRead(GameDataRecord record)
        {
            try
            {
                return GameDataSnapshot.Read(record, store.Stored, log);
            }
            catch (Exception error) when (error is ToabaException || error is IOException || error is UnauthorizedAccessException)
            {
                return null;
            }
        }

        async Task<bool> ApplyPendingAsync(CancellationToken cancellation)
        {
            var applied = false;
            await store.InTurn(async () =>
            {
                var next = pending;
                if (next == null)
                    return;
                GameDataSnapshot read;
                try
                {
                    read = await Threads.Run(() => GameDataSnapshot.Read(next, store.Stored, log));
                }
                catch (Exception)
                {
                    pending = null;
                    await Threads.Run(() => store.DropPending(key));
                    throw;
                }
                await Threads.Run(() =>
                {
                    store.Switch(key, next);
                    store.Evict();
                });
                Persist();
                current = next;
                pending = null;
                snapshot = read;
                applied = true;
            }, cancellation);
            return applied;
        }

        async Task CheckOnceAsync()
        {
            for (var round = 1; ; round++)
            {
                var bookmark = GameDataBookmark.Read(await api.SendAsync("GET", bookmarkPath));
                var sha256 = bookmark.Manifest.Sha256;
                minimum = null;
                if (sha256 == current?.ManifestSha256)
                {
                    // The bookmark went back to the deploy in use.
                    if (pending != null)
                        await store.InTurn(async () =>
                        {
                            pending = null;
                            await Threads.Run(() => store.DropPending(key));
                        }, CancellationToken.None);
                    return;
                }
                if (sha256 == pending?.ManifestSha256)
                    return;
                if (GameVersion.IsBelow(gameVersion, bookmark.MinClientVersion))
                {
                    minimum = bookmark.MinClientVersion;
                    return;
                }
                var (record, moved) = await store.Guarded(() => DownloadAsync(bookmark));
                if (record != null)
                {
                    await store.InTurn(async () =>
                    {
                        await Threads.Run(() => store.SavePending(key, record));
                        Persist();
                        pending = record;
                    }, CancellationToken.None);
                    if (IsLoaded)
                        Events.Raise(UpdateDownloaded);
                    return;
                }
                if (round == FileFetch.Rounds)
                    throw moved;
                await api.WaitAsync(TimeSpan.FromSeconds(round), CancellationToken.None);
            }
        }

        // The deploy's record once all its files are on the device, or why the bookmark looks moved.
        async Task<(GameDataRecord, ToabaException)> DownloadAsync(GameDataBookmark bookmark)
        {
            store.CreateFolders();
            var manifestFile = new ManifestEntry
            {
                Path = "manifest", Sha256 = bookmark.Manifest.Sha256, SizeBytes = bookmark.Manifest.SizeBytes,
            };
            // Files no record names yet are kept from eviction until the game closes.
            store.Hold(manifestFile.Sha256);
            var moved = await FetchAsync(new List<ManifestEntry> { manifestFile }, store.PartLength(manifestFile));
            if (moved != null)
                return (null, moved);
            var manifest = await Threads.Run(() => GameDataManifest.Read(File.ReadAllText(store.Stored(manifestFile.Sha256))));
            var files = new List<ManifestEntry> { manifestFile };
            files.AddRange(manifest.Templates.SelectMany(template => template.Parts.Select(part => new ManifestEntry
            {
                Path = $"{template.Id}/{part.Part}", Sha256 = part.Sha256, SizeBytes = part.SizeBytes,
            })));
            foreach (var file in files)
                store.Hold(file.Sha256);
            var missing = await Threads.Run(() => store.Missing(files));
            moved = await FetchAsync(missing.Files, missing.PartBytes);
            if (moved != null)
                return (null, moved);
            return (new GameDataRecord
            {
                Format = 1,
                Entries = files.ToArray(),
                Change = manifest.Change,
                DeployTime = bookmark.Change.DeployTime,
                ManifestSha256 = manifestFile.Sha256,
                DefinitionsSha256 = manifest.Definitions.Sha256,
            }, null);
        }

        Task<ToabaException> FetchAsync(List<ManifestEntry> files, long done) => FileFetch.FetchAsync(
            api, store, files, done, file => filesPath + file.Sha256, () => null, null, CancellationToken.None);

        async void CheckInBackground()
        {
            try
            {
                await CheckAsync();
            }
            catch (ToabaException)
            {
            }
        }

        // In the browser, files reach IndexedDB once the file system is synced.
        static void Persist()
        {
#if !UNITY_EDITOR && UNITY_WEBGL
            ToabaPersistFiles();
#endif
        }

#if !UNITY_EDITOR && UNITY_WEBGL
        [DllImport("__Internal")]
        static extern void ToabaPersistFiles();
#endif
    }
}
