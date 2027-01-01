using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    internal sealed class GameDataService
    {
        const string Key = "game_data";
        const string UnknownVersion = "unknown"; // on an answer stored from an earlier run
        const double SpreadSeconds = 60;
        const double GiftSeconds = 120;
        static readonly TimeSpan StartWait = TimeSpan.FromSeconds(3);
        static readonly TimeSpan PublishDelay = TimeSpan.FromSeconds(1);

        internal static string ChannelPath(string appId, string channel) =>
            $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/channels/{Uri.EscapeDataString(channel)}";

        internal static string NoGameData(string channel) =>
            channel == PlayersService.MainChannel ? "The app serves no game data yet." : $"Channel {channel} serves no game data yet.";

        readonly string appId;
        readonly ApiClient api;
        readonly PlayersService players;
        readonly HashStore store;
        readonly FileFetch fetch;
        readonly string gameVersion;
        readonly Action<string> log;
        readonly bool development;
        readonly SharedTask loading;
        readonly SharedTask checking;
        readonly SharedTask asking;
        readonly ClockService clock;
        readonly System.Random random = new System.Random();
        GameDataRecord pending; // a complete download
        volatile GameDataSnapshot snapshot;
        LiveValues live = LiveValues.None; // the last answer
        Task atStart = Task.CompletedTask; // the first load's wait for what's live
        double? askAt; // in ApiClient.Realtime seconds
        double giftsSince; // when an answer last named a new gift, in the same seconds
        string answeredVersion; // of live values a function had and the game doesn't

        public string Channel => snapshot?.Channel;

        public string Bookmark => snapshot?.Bookmark;

        public bool IsLoaded => snapshot != null;

        public bool HasUpdate => pending != null || LiveChanged;

        bool LiveChanged => snapshot is { } inUse && !live.Same(inUse.Deploy.Live);

        public event Action UpdateDownloaded;

        /// <summary>Raised when the game starts using game data: at the first load and at each move.</summary>
        internal event Action Used;

        /// <summary>Raised when a gift or a counter reset the game waited for is in the player's state.</summary>
        internal event Action GiftArrived;

        /// <summary>The deploy in use, or null before the first load.</summary>
        internal GameDataSnapshot Current => snapshot;

        internal GameDataSnapshot Snapshot => snapshot ?? throw NotLoaded();

        internal GameDataService(
            string appId,
            ApiClient api,
            PlayersService players,
            ClockService clock,
            string folder = null,
            string gameVersion = null,
            Action<string> log = null,
            Func<string, long?> freeSpace = null,
            AppLifecycle lifecycle = null)
        {
            var filesPath = $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/files/";
            this.appId = appId;
            this.api = api;
            this.players = players;
            this.clock = clock;
            store = new HashStore(
                folder ?? Path.Combine(Application.persistentDataPath, "Toaba", "GameData", appId),
                freeSpace ?? Disk.FreeSpace);
            fetch = new FileFetch(api, store, file => filesPath + file.Sha256);
            this.gameVersion = gameVersion ?? Application.version;
            this.log = log ?? Debug.LogWarning;
            development = Debug.isDebugBuild;
            loading = new SharedTask(LoadOnceAsync, keepSuccess: true);
            checking = new SharedTask(CheckOnceAsync);
            asking = new SharedTask(AskOnceAsync);
            players.SessionChanged += () =>
            {
                if (!IsLoaded)
                    return;
                var moved = players.Channel != (pending?.Channel ?? snapshot.Channel);
                if (moved)
                    CheckInBackground();
                if (moved || players.PlayerId != live.Player)
                    AskInBackground();
            };
            if (lifecycle != null)
            {
                lifecycle.Updated += Poll;
                lifecycle.Resumed += () =>
                {
                    if (!IsLoaded)
                        return;
                    CheckInBackground();
                    AskInBackground();
                };
            }
        }

        /// <summary>
        /// Loads the game data on the device, first moving to a deploy downloaded in full on an
        /// earlier launch, then checks for a newer deploy in the background. With no game data on
        /// the device, it waits for the whole deploy the player's channel serves. After a move to
        /// another channel it waits for that channel's deploy, and loads the data on the device when
        /// the download fails. It waits for <see cref="Players.ReadyAsync"/> first, then up to 3
        /// seconds for what live campaigns change for the signed-in player.
        /// </summary>
        public async Awaitable LoadAsync(CancellationToken cancellation = default) => await loading.RunAsync(cancellation);

        /// <summary>
        /// Moves to the deploy downloaded in the background and to what live campaigns change now, if
        /// either is new, and returns whether it did. Call it at a moment the game chooses, such as
        /// between matches.
        /// </summary>
        public async Awaitable<bool> ApplyAsync(CancellationToken cancellation = default)
        {
            EnsureLoaded();
            var applied = await ApplyPendingAsync(cancellation);
            if (applied)
                Moved();
            return applied;
        }

        /// <summary>
        /// Checks for another deploy and for what live campaigns change, downloads the deploy or waits
        /// for the download under way, and moves to them. Returns whether it moved. Call it when a
        /// function answers game_data_changed.
        /// </summary>
        public async Awaitable<bool> UpdateAsync(CancellationToken cancellation = default)
        {
            EnsureLoaded();
            await Task.WhenAll(CheckAsync(cancellation), AskAsync(cancellation));
            if (answeredVersion != null)
            {
                // Functions get a published campaign up to a second after the game can.
                answeredVersion = null;
                await api.WaitAsync(PublishDelay, cancellation);
            }
            return await ApplyAsync(cancellation);
        }

        /// <summary>The version of the live values the game shows the player; null when they aren't known.</summary>
        internal string LiveVersion(string player)
        {
            if (!IsLoaded)
                return null;
            var shown = LiveChanged ? snapshot.Deploy.Live : live;
            return shown.Player == player ? shown.Version : null;
        }

        /// <summary>
        /// A function read the deploy with this hash and live values of this version, and changed these
        /// lists of the player's state. A deploy the game holds neither in use nor pending starts a
        /// check. Another version asks again soon, or at once when collectibles or counters changed, which
        /// segments depend on, or may have.
        /// </summary>
        internal void Answered(string sha256, string liveVersion, string changedState)
        {
            if (!IsLoaded)
                return;
            if (sha256 != null && sha256 != snapshot.ManifestSha256 && sha256 != pending?.ManifestFile.Sha256)
                CheckInBackground();
            if (liveVersion == null)
                return;
            if (liveVersion == UnknownVersion)
            {
                AskNow();
                return;
            }
            answeredVersion = liveVersion == live.Version ? null : liveVersion;
            var moved = StateService.Named(changedState)?.Any(list => list is StateService.Collectibles or StateService.Counters) == true;
            if (moved && (answeredVersion != null || asking.Running))
                AskNow();
            else if (answeredVersion != null)
                AskSoon();
        }

        /// <summary>Asks what's live at the next frame, or after the request under way, which may be from before a change.</summary>
        internal void AskNow() => askAt = api.Realtime;

        internal void CheckNow()
        {
            CheckInBackground();
            AskNow();
        }

        internal void Poll()
        {
            if (!IsLoaded || asking.Running)
                return;
            if (clock.TryGetUtcNow(out var now) && live.Expired(now))
                AskSoon();
            if (api.Realtime >= askAt)
                AskInBackground();
        }

        // At a random moment, so games don't all ask at once when a campaign starts.
        void AskSoon() => askAt ??= api.Realtime + random.NextDouble() * SpreadSeconds;

        async Task AskOnceAsync()
        {
            LiveValues answer;
            do
                answer = await LiveNowAsync();
            while (answer == null);
            var changed = !answer.Same(live);
            var awaited = live.Player == answer.Player ? live.PendingEvents : Array.Empty<string>();
            live = answer;
            if (answeredVersion == answer.Version)
                (answeredVersion, askAt) = (null, null);
            if (changed && HasUpdate)
                Events.Raise(UpdateDownloaded);
            FollowGifts(awaited);
        }

        // While gifts are on their way, asks again after longer and longer pauses, until two minutes after the last new one.
        void FollowGifts(string[] awaited)
        {
            var now = api.Realtime;
            if (live.PendingEvents.Except(awaited).Any())
                giftsSince = now;
            if (live.PendingEvents.Any() && now - giftsSince < GiftSeconds)
                askAt = Math.Min(askAt ?? double.MaxValue, now + Math.Max(1, now - giftsSince));
            if (awaited.Except(live.PendingEvents).Any())
                Events.Raise(GiftArrived);
        }

        // Null when another player signed in, or the channel changed, before the answer came.
        async Task<LiveValues> LiveNowAsync()
        {
            askAt = null;
            var (player, channel) = (players.PlayerId, players.Channel);

            bool Outdated() => (player, channel) != (players.PlayerId, players.Channel);

            try
            {
                var answer = player == null
                    ? LiveValues.None
                    : LiveValues.Read(await players.SendAuthorizedAsync("GET", LiveValues.Path, null, CancellationToken.None), player);
                return Outdated() ? null : answer;
            }
            catch (ToabaException) when (Outdated())
            {
                return null;
            }
            catch (ToabaException)
            {
                AskSoon();
                throw;
            }
        }

        /// <summary>
        /// Asks for the player's channel and downloads a deploy other than the one in use: as
        /// pending, or as the one in use when none is loaded.
        /// </summary>
        internal Task CheckAsync(CancellationToken cancellation = default) => checking.RunAsync(cancellation);

        /// <summary>Asks for what live campaigns change for the player.</summary>
        internal Task AskAsync(CancellationToken cancellation = default) => asking.RunAsync(cancellation);

        async Task LoadOnceAsync()
        {
            var opened = await store.OpenAsync<GameDataRecord>(Key);
            var (inUse, pendingRecord) = (Valid(opened.Current), Valid(opened.Pending));
            await players.StartedUp;
            if (players.IsSignedIn)
                atStart = api.WaitAtMostAsync(QuietlyAsync(() => AskAsync()), StartWait);
            if ((pendingRecord ?? inUse)?.Channel is { } deviceChannel && deviceChannel != players.Channel)
                await QuietlyAsync(() => CheckAsync());
            var fromDevice = !IsLoaded && await LoadFromDeviceAsync(pendingRecord, inUse);
            if (!IsLoaded)
                await DownloadFirstAsync();
            if (fromDevice || players.Channel != Channel)
                CheckInBackground();
            if (players.PlayerId != live.Player && askAt == null)
                AskInBackground();
            Moved();
        }

        async Task<bool> LoadFromDeviceAsync(GameDataRecord pendingRecord, GameDataRecord inUse)
        {
            pending = pendingRecord;
            await QuietlyAsync(() => ApplyPendingAsync(CancellationToken.None));
            if (!IsLoaded && inUse != null)
                await store.InTurn(async () =>
                {
                    try
                    {
                        snapshot = await ReadAsync(inUse);
                    }
                    catch (Exception error) when (Recoverable(error))
                    {
                        await store.ForgetAsync(Key);
                    }
                }, CancellationToken.None);
            return IsLoaded;
        }

        async Task DownloadFirstAsync()
        {
            try
            {
                await CheckAsync();
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NetworkError)
            {
                throw new ToabaException(error.Code, "The device has no game data yet and couldn't download it. " + error.Message);
            }
            if (!IsLoaded)
                throw GameDataManifest.Unreadable();
        }

        void Moved()
        {
            Events.Raise(Used);
            // An answer that came during the read.
            if (LiveChanged)
                Events.Raise(UpdateDownloaded);
            if (development)
                Debug.Log($"Game data loaded from channel {Channel} (bookmark {Bookmark}).");
        }

        static GameDataRecord Valid(GameDataRecord record) => record?.ManifestFile?.IsValid() == true ? record : null;

        Task<bool> ApplyPendingAsync(CancellationToken cancellation) => store.InTurn(async () =>
        {
            if (!HasUpdate)
                return false;
            try
            {
                await UseAsync(pending ?? snapshot.Record);
            }
            catch (Exception)
            {
                await DropPendingAsync();
                throw;
            }
            pending = null;
            return true;
        }, cancellation);

        // Reads a deploy and makes it the one in use, in place of the pending one. Runs in the store's turn.
        async Task UseAsync(GameDataRecord record)
        {
            var read = await ReadAsync(record);
            if (record != snapshot?.Record)
                await store.SwitchAsync(Key, record.Hashes(), record);
            snapshot = read;
        }

        // Reads a deploy through the types registered now. When it can't, its damaged files are
        // deleted, so the next download fetches them again.
        async Task<GameDataSnapshot> ReadAsync(GameDataRecord record)
        {
            await atStart;
            var schema = GameDataSchema.Registered;
            var values = live;
            GameDataSnapshot read;
            try
            {
                read = await Threads.RunAsync(() => GameDataReader.ReadAsync(record, store.Stored, schema, log, values));
            }
            catch (Exception error) when (Recoverable(error))
            {
                await store.DeleteDamagedAsync(record.Hashes());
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
            return store.DropPendingAsync(Key);
        }

        async Task CheckOnceAsync()
        {
            var channel = await players.ChannelAsync();
            var loaded = IsLoaded;
            var downloaded = await CheckChannelAsync(channel);
            // A check asked for while this one runs joins it, so this one checks again when the channel changed.
            while (loaded && channel != players.Channel)
                downloaded = await CheckChannelAsync(channel = players.Channel);
            // A first launch's download is the deploy in use; later ones are updates.
            if (downloaded && HasUpdate)
                Events.Raise(UpdateDownloaded);
        }

        Task<bool> CheckChannelAsync(string channel) => fetch.InRoundsAsync<bool>(async _ =>
        {
            var bookmark = GameDataChannel.Read(await AskChannelAsync(channel)).Bookmark;
            var sha256 = bookmark.Manifest.Sha256;
            if (sha256 == snapshot?.ManifestSha256)
            {
                await store.InTurn(() => RelabelInUseAsync(channel, bookmark.Id), CancellationToken.None);
                return (false, null);
            }
            if (channel == pending?.Channel && sha256 == pending.ManifestFile.Sha256)
                return (false, null);
            if (GameVersion.IsBelow(gameVersion, bookmark.MinClientVersion))
            {
                if (!IsLoaded)
                    throw new ToabaException(ErrorCodes.UpdateRequired,
                        $"The game data needs version {bookmark.MinClientVersion} of the game or later, and the device has none yet. Update the game.");
                return (false, null);
            }
            var (record, moved) = await store.Guarded(() => DownloadAsync(channel, bookmark));
            return (record != null, moved);
        }, CancellationToken.None);

        async Task<ApiResponse> AskChannelAsync(string channel)
        {
            try
            {
                return await api.SendAsync("GET", ChannelPath(appId, channel));
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                throw new ToabaException(error.Code, NoGameData(channel), error.Status, requestId: error.RequestId);
            }
        }

        // The deploy in use is the one the channel serves now, under this channel and bookmark. Runs in the store's turn.
        Task RelabelInUseAsync(string channel, string bookmark)
        {
            var inUse = snapshot.Record;
            if (inUse.Channel == channel && inUse.Bookmark == bookmark)
                return pending == null ? Task.CompletedTask : DropPendingAsync();
            var relabeled = inUse.Relabeled(channel, bookmark);
            snapshot = snapshot.Deploy.Snapshot(relabeled);
            pending = null;
            return store.SwitchAsync(Key, relabeled.Hashes(), relabeled);
        }

        // Downloads a deploy and keeps it, or returns why the bookmark looks moved.
        async Task<(GameDataRecord, ToabaException)> DownloadAsync(string channel, GameDataBookmark bookmark)
        {
            store.CreateFolders();
            var manifestFile = bookmark.Manifest;
            store.Hold(manifestFile.Sha256);
            var moved = await fetch.FetchAsync(new[] { manifestFile }, store.PartLength(manifestFile), null, CancellationToken.None);
            if (moved != null)
                return (null, moved);
            var manifest = await Threads.Run(() => GameDataManifest.Read(File.ReadAllText(store.Stored(manifestFile.Sha256))));
            var parts = manifest.Parts().ToList();
            foreach (var part in parts)
                store.Hold(part.Sha256);
            var missing = await store.MissingAsync(parts);
            moved = await fetch.FetchAsync(missing.Files, missing.PartBytes, null, CancellationToken.None);
            if (moved != null)
                return (null, moved);
            var record = new GameDataRecord { Channel = channel, Bookmark = bookmark.Id, ManifestFile = manifestFile, Manifest = manifest };
            var kept = await store.InTurn(async () =>
            {
                if (!IsLoaded)
                {
                    await UseAsync(record);
                    return record;
                }
                if (channel != players.Channel)
                    return null;
                await store.SavePendingAsync(Key, record.Hashes(), record);
                pending = record;
                return record;
            }, CancellationToken.None);
            return (kept, null);
        }

        void CheckInBackground() => SharedTask.RunInBackground(() => CheckAsync());

        void AskInBackground() => SharedTask.RunInBackground(() => AskAsync());

        void EnsureLoaded()
        {
            if (!IsLoaded)
                throw NotLoaded();
        }

        static ToabaException NotLoaded() =>
            new ToabaException(ErrorCodes.GameDataNotLoaded, "The game data isn't loaded: await Toaba.GameData.LoadAsync() first.");

        static async Task QuietlyAsync(Func<Task> attempt)
        {
            try
            {
                await attempt();
            }
            catch (Exception error) when (Recoverable(error))
            {
            }
        }

        static bool Recoverable(Exception error) =>
            error is ToabaException || error is IOException || error is UnauthorizedAccessException;
    }
}
