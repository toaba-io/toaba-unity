using System;
using System.IO;
using System.Linq;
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
        internal const string NoDefault = "The app has no default bookmark, or it serves no game data yet.";

        /// <summary>A bookmark's name trimmed, or null for the app's default when empty.</summary>
        internal static string Named(string bookmark) => string.IsNullOrWhiteSpace(bookmark) ? null : bookmark.Trim();

        /// <summary>The game data route of a bookmark, or of the app's default when empty.</summary>
        internal static string BookmarkPath(string appId, string bookmark) =>
            Named(bookmark) is { } name
                ? $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/bookmarks/{Uri.EscapeDataString(name)}"
                : $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/default_bookmark";

        readonly ApiClient api;
        readonly HashStore store;
        readonly FileFetch fetch;
        readonly string named;
        readonly string bookmarkPath;
        readonly string key;
        readonly string gameVersion;
        readonly Action<string> log;
        readonly bool development;
        readonly SharedTask<bool> loading;
        readonly SharedTask<bool> checking;
        GameDataRecord pending; // a complete download
        volatile GameDataSnapshot snapshot;

        public string Bookmark => snapshot?.Bookmark ?? named;

        public bool IsLoaded => snapshot != null;

        public bool HasUpdate => pending != null;

        public event Action UpdateDownloaded;

        /// <summary>The deploy in use, or null before the first load.</summary>
        internal GameDataSnapshot Current => snapshot;

        internal GameDataSnapshot Snapshot => snapshot
            ?? throw new ToabaException(ErrorCodes.GameDataNotLoaded, "The game data isn't loaded: await Toaba.GameData.LoadAsync() first.");

        /// <param name="log">Where warnings about reads go; Debug.LogWarning by default.</param>
        /// <param name="lifecycle">The game's, whose resume starts a check; none in tests.</param>
        internal GameDataService(
            string appId,
            ApiClient api,
            string bookmark,
            string folder = null,
            string gameVersion = null,
            Action<string> log = null,
            Func<string, long?> freeSpace = null,
            AppLifecycle lifecycle = null)
        {
            named = Named(bookmark);
            bookmarkPath = BookmarkPath(appId, bookmark);
            var filesPath = $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/files/";
            key = Crypto.Hex(Crypto.Sha256(bookmarkPath));
            this.api = api;
            store = new HashStore(
                folder ?? Path.Combine(Application.persistentDataPath, "Toaba", "GameData", appId),
                freeSpace ?? Disk.FreeSpace);
            fetch = new FileFetch(api, store, file => filesPath + file.Sha256);
            this.gameVersion = gameVersion ?? Application.version;
            this.log = log ?? Debug.LogWarning;
            development = Debug.isDebugBuild;
            loading = new SharedTask<bool>(LoadOnceAsync, keepSuccess: true);
            checking = new SharedTask<bool>(CheckOnceAsync);
            if (lifecycle != null)
                lifecycle.Resumed += () =>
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
        public async Awaitable LoadAsync(CancellationToken cancellation = default) => await loading.RunAsync(cancellation);

        /// <summary>
        /// Moves to the deploy downloaded in the background, if there is one, and returns whether
        /// it did. Call it at a moment the game chooses, such as between matches.
        /// </summary>
        public async Awaitable<bool> ApplyAsync(CancellationToken cancellation = default)
        {
            _ = Snapshot;
            return await ApplyPendingAsync(cancellation);
        }

        /// <summary>
        /// Asks for the bookmark and downloads a newer deploy: as pending, or as the one in use when
        /// none is loaded.
        /// </summary>
        internal Task<bool> CheckAsync(CancellationToken cancellation = default) => checking.RunAsync(cancellation);

        async Task<bool> LoadOnceAsync()
        {
            pending = await Threads.Run(() =>
            {
                store.Open(key);
                return Load(pending: true);
            });
            var applied = false;
            try
            {
                applied = await ApplyPendingAsync(CancellationToken.None);
            }
            catch (Exception error) when (Unreadable(error))
            {
            }
            if (!applied)
                await store.InTurn(async () =>
                {
                    if (Load(pending: false) is { } current)
                        try
                        {
                            snapshot = await ReadAsync(current);
                        }
                        catch (Exception error) when (Unreadable(error))
                        {
                            await Threads.Run(() => store.Forget(key));
                        }
                }, CancellationToken.None);
            if (IsLoaded)
            {
                CheckInBackground();
                return true;
            }
            try
            {
                await CheckAsync();
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NetworkError)
            {
                throw new ToabaException(error.Code, "The device has no game data yet and couldn't download it. " + error.Message);
            }
            return IsLoaded ? true : throw GameDataManifest.Unreadable();
        }

        GameDataRecord Load(bool pending) =>
            store.Load<GameDataRecord>(key, pending) is { } record && (record.ManifestFile?.IsValid() ?? false) ? record : null;

        async Task<bool> ApplyPendingAsync(CancellationToken cancellation)
        {
            var applied = false;
            await store.InTurn(async () =>
            {
                if (pending == null)
                    return;
                try
                {
                    await UseAsync(pending);
                }
                catch (Exception)
                {
                    await DropPendingAsync();
                    throw;
                }
                pending = null;
                applied = true;
            }, cancellation);
            return applied;
        }

        // Reads a deploy and makes it the one in use, in place of the pending one. Runs in the store's turn.
        async Task UseAsync(GameDataRecord record)
        {
            var read = await ReadAsync(record);
            await Threads.Run(() => store.Switch(key, record.Hashes(), record));
            snapshot = read;
        }

        // Reads a deploy through the types registered now. When it can't, its damaged files are
        // deleted, so the next download fetches them again.
        async Task<GameDataSnapshot> ReadAsync(GameDataRecord record)
        {
            var schema = GameDataSchema.Registered;
            GameDataSnapshot read;
            try
            {
                read = await Threads.RunAsync(() => GameDataReader.ReadAsync(record, store.Stored, schema, log));
            }
            catch (Exception error) when (Unreadable(error))
            {
                // Without its manifest, only the manifest's file is known.
                var hashes = record.Manifest == null ? new[] { record.ManifestFile.Sha256 } : record.Hashes();
                await Threads.RunAsync(async () =>
                {
                    await store.DeleteDamagedAsync(hashes);
                    return true;
                });
                throw;
            }
            if (development && schema != null
                && !string.Equals(schema.DefinitionsSha256, read.DefinitionsSha256, StringComparison.OrdinalIgnoreCase))
                log("The game data has definitions different from the ones its code was generated from. Generate the game data code again.");
            return read;
        }

        // Runs in the store's turn.
        Task DropPendingAsync()
        {
            pending = null;
            return Threads.Run(() => store.DropPending(key));
        }

        async Task<bool> CheckOnceAsync()
        {
            var downloaded = await fetch.InRoundsAsync<bool>(async _ =>
            {
                var bookmark = GameDataBookmark.Read(await AskBookmarkAsync());
                var sha256 = bookmark.Manifest.Sha256;
                if (sha256 == snapshot?.ManifestSha256)
                {
                    // The bookmark went back to the deploy in use.
                    if (pending != null)
                        await store.InTurn(DropPendingAsync, CancellationToken.None);
                    return (false, null);
                }
                if (sha256 == pending?.ManifestFile.Sha256)
                    return (false, null);
                if (GameVersion.IsBelow(gameVersion, bookmark.MinClientVersion))
                {
                    if (!IsLoaded)
                        throw new ToabaException(ErrorCodes.UpdateRequired,
                            $"The game data needs version {bookmark.MinClientVersion} of the game or later, and the device has none yet. Update the game.");
                    return (false, null);
                }
                var (record, moved) = await store.Guarded(() => DownloadAsync(bookmark));
                return (record != null, moved);
            }, CancellationToken.None);
            // On a first launch the download is the deploy in use, not an update.
            if (downloaded && HasUpdate)
                Events.Raise(UpdateDownloaded);
            return downloaded;
        }

        async Task<ApiResponse> AskBookmarkAsync()
        {
            try
            {
                return await api.SendAsync("GET", bookmarkPath);
            }
            catch (ToabaException error) when (named == null && error.Code == ErrorCodes.NotFound)
            {
                throw new ToabaException(error.Code, NoDefault, error.Status, requestId: error.RequestId);
            }
        }

        // Downloads a deploy and keeps it, or returns why the bookmark looks moved.
        async Task<(GameDataRecord, ToabaException)> DownloadAsync(GameDataBookmark bookmark)
        {
            store.CreateFolders();
            var manifestFile = bookmark.Manifest;
            // Files no record names yet are kept from eviction until the game closes.
            store.Hold(manifestFile.Sha256);
            var moved = await fetch.FetchAsync(new[] { manifestFile }, store.PartLength(manifestFile), null, CancellationToken.None);
            if (moved != null)
                return (null, moved);
            var manifest = await Threads.Run(() => GameDataManifest.Read(File.ReadAllText(store.Stored(manifestFile.Sha256))));
            var parts = manifest.Parts().ToList();
            foreach (var part in parts)
                store.Hold(part.Sha256);
            var missing = await Threads.Run(() => store.Missing(parts));
            moved = await fetch.FetchAsync(missing.Files, missing.PartBytes, null, CancellationToken.None);
            if (moved != null)
                return (null, moved);
            var record = new GameDataRecord { Bookmark = bookmark.Id, ManifestFile = manifestFile, Manifest = manifest };
            await store.InTurn(async () =>
            {
                if (IsLoaded)
                {
                    await Threads.Run(() => store.SavePending(key, record.Hashes(), record));
                    pending = record;
                }
                else
                    await UseAsync(record);
            }, CancellationToken.None);
            return (record, null);
        }

        void CheckInBackground() => SharedTask.RunInBackground(() => CheckAsync());

        static bool Unreadable(Exception error) =>
            error is ToabaException || error is IOException || error is UnauthorizedAccessException;
    }
}
