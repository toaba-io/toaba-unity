using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine;
using UnityEngine.Scripting;

namespace Toaba
{
    internal sealed class StateService
    {
        const string Path = "/v1/state/players/me";
        const string PageSize = "1000";
        internal const string Collectibles = "collectibles";
        internal const string Counters = "counters";
        const string Records = "records";
        static readonly string[] Lists = { Collectibles, Counters, Records };

        readonly PlayersService players;
        readonly ClockService clock;
        readonly Action<string> log;
        readonly SharedTask loading;
        readonly SharedTask catchingUp;
        volatile StateSnapshot snapshot;
        string owner;
        int generation;
        (long Revision, string[] Lists) answered;
        bool following;

        public bool IsLoaded => snapshot != null;

        public event Action Changed;

        internal StateSnapshot Snapshot => snapshot
            ?? throw new ToabaException(ErrorCodes.StateNotLoaded, "The player's state isn't loaded: await Toaba.State.LoadAsync() first.");

        internal StateService(PlayersService players, ClockService clock, AppLifecycle lifecycle = null, Action<string> log = null)
        {
            this.players = players;
            this.clock = clock;
            this.log = log ?? Debug.LogWarning;
            loading = new SharedTask(LoadOnceAsync, keepSuccess: true);
            catchingUp = new SharedTask(CatchUpOnceAsync);
            players.SessionChanged += () =>
            {
                if (!following || owner == players.PlayerId)
                    return;
                if (owner != null)
                    Clear();
                if (players.IsSignedIn)
                    LoadInBackground();
            };
            clock.Synced += Poll;
            if (lifecycle != null)
            {
                lifecycle.Updated += Poll;
                lifecycle.Resumed += () =>
                {
                    if (IsLoaded)
                        _ = CatchUpAsync();
                    else if (following && players.IsSignedIn)
                        LoadInBackground();
                };
            }
        }

        /// <summary>
        /// Loads the signed-in player's collectibles, counters and records. Call it once, after sign-in at launch:
        /// from then on a function call returns once the game holds what it changed, gifts from
        /// campaigns show as they arrive, the state catches up with changes made elsewhere when the
        /// app returns to the foreground, and the state of a player who signs in next is loaded in
        /// place of the last one's. Awaiting it after a sign-in joins a load under way and throws its
        /// error.
        /// </summary>
        /// <exception cref="ToabaException">
        /// <c>network_error</c> when the state couldn't be read; <see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.
        /// </exception>
        public async Awaitable LoadAsync(CancellationToken cancellation = default) => await loading.RunAsync(cancellation);

        internal Task AnsweredAsync(string player, string revision, string changed) =>
            long.TryParse(revision, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) && snapshot?.Player == player
                ? CatchUpOrWarnAsync(() => CatchUpAsync(player, parsed, Named(changed)))
                : Task.CompletedTask;

        /// <summary>Takes in what changed outside this game's calls, once a load under way is done.</summary>
        internal Task CatchUpAsync() => CatchUpOrWarnAsync(ReadChangesAsync);

        /// <summary>Takes in what a purchase changed, or reads it when that isn't known or other changes are missing.</summary>
        internal async Task ChangedAsync(string player, ChangedState changed)
        {
            if (changed == null || snapshot?.Player != player)
                await ReadChangesAsync();
            else if (!catchingUp.Running && changed.Revision == snapshot.Revision + 1)
                Use(snapshot.With(changed.Revision, changed.Collectibles, changed.Counters, Array.Empty<RecordRow>(), log));
            else
                await CatchUpAsync(player, changed.Revision);
        }

        /// <summary>The lists a function says it changed; null when it names none, or one this SDK doesn't know.</summary>
        internal static string[] Named(string changed) =>
            changed?.Split(',').Select(name => name.Trim()).ToArray() is { } names && names.All(Lists.Contains) ? names : null;

        async Task ReadChangesAsync()
        {
            if (loading.Running)
                await loading.RunAsync();
            if (snapshot is { } held)
                await CatchUpAsync(held.Player, await RevisionAsync());
        }

        async Task LoadOnceAsync()
        {
            var player = await players.SignedInPlayerAsync();
            var start = generation;
            owner = player;
            following = true;
            var revision = await RevisionAsync();
            var (collectibles, counters, records) = await ListsAsync(0);
            if (!Current(start, player))
                throw new ToabaException(ErrorCodes.NetworkError, "The player changed before their state was loaded.");
            Use(new StateSnapshot(player).With(revision, collectibles, counters, records, log));
        }

        async Task CatchUpAsync(string player, long revision, string[] lists = null)
        {
            while (snapshot is { } held && held.Player == player && revision > held.Revision)
            {
                if (revision > answered.Revision)
                    answered = (revision, lists);
                await catchingUp.RunAsync();
            }
        }

        async Task CatchUpOnceAsync()
        {
            var held = snapshot;
            var start = generation;
            var (revision, lists) = answered;
            var (collectibles, counters, records) = await ListsAsync(held.Revision, revision == held.Revision + 1 ? lists : null);
            if (Current(start, held.Player))
                Use(held.With(revision, collectibles, counters, records, log));
        }

        bool Current(int start, string player) => start == generation && players.PlayerId == player;

        void Use(StateSnapshot next)
        {
            snapshot = next.At(snapshot?.Now).At(clock.TryGetUtcNow(out var now) ? now : null);
            Events.Raise(Changed);
        }

        internal void Poll()
        {
            if (snapshot?.NextLapse is not { } next || !clock.TryGetUtcNow(out var now) || now < next)
                return;
            snapshot = snapshot.At(now);
            Events.Raise(Changed);
        }

        void Clear()
        {
            var wasLoaded = snapshot != null;
            generation++;
            snapshot = null;
            owner = null;
            answered = default;
            loading.Forget();
            if (wasLoaded)
                Events.Raise(Changed);
        }

        void LoadInBackground() => SharedTask.RunInBackground(() => loading.RunAsync());

        async Task CatchUpOrWarnAsync(Func<Task> catchUp)
        {
            try
            {
                await catchUp();
            }
            catch (Exception error)
            {
                log($"The player's state couldn't catch up ({error.Message}). It catches up at the next function call or when the app returns to the foreground.");
            }
        }

        async Task<long> RevisionAsync() =>
            (await players.SendAuthorizedAsync("GET", Path, null, CancellationToken.None)).Data<StateRow>().Revision;

        async Task<(List<CollectibleRow>, List<CounterRow>, List<RecordRow>)> ListsAsync(long after, string[] lists = null)
        {
            var collectibles = ListAsync<CollectibleRow>(Collectibles, after, lists);
            var counters = ListAsync<CounterRow>(Counters, after, lists);
            var records = ListAsync<RecordRow>(Records, after, lists);
            await Task.WhenAll(collectibles, counters, records);
            return (collectibles.Result, counters.Result, records.Result);
        }

        async Task<List<T>> ListAsync<T>(string list, long after, string[] lists)
        {
            var rows = new List<T>();
            if (lists?.Contains(list) == false)
                return rows;
            var token = "";
            do
            {
                var query = new[]
                {
                    ("page_size", PageSize),
                    ("filter", after > 0 ? "state_revision > " + after.ToString(CultureInfo.InvariantCulture) : ""),
                    ("page_token", token),
                }.Where(parameter => parameter.Item2 != "");
                var page = (await players.SendAuthorizedAsync(
                    "GET", $"{Path}/{list}?{ApiClient.QueryString(query)}", null, CancellationToken.None)).Body<Page<T>>();
                rows.AddRange(page.Data);
                token = page.NextPageToken ?? "";
            } while (token != "");
            return rows;
        }
    }

    [Preserve]
    internal sealed class StateRow
    {
        public long Revision;
    }

    [Preserve]
    internal sealed class ChangedState
    {
        public long Revision;
        public CollectibleRow[] Collectibles = Array.Empty<CollectibleRow>();
        public CounterRow[] Counters = Array.Empty<CounterRow>();
    }

    [Preserve]
    internal sealed class CollectibleRow
    {
        public long Id;
        public long Quantity;
    }

    [Preserve]
    internal sealed class CounterRow
    {
        public long Counter;
        public long Subject;
        public long Value;
        public DateTimeOffset? UpdateTime;
        public DateTimeOffset? ExpireTime;
    }

    [Preserve]
    internal sealed class RecordRow
    {
        public long Template;
        public string Key = "";
        public JObject Data;
        public DateTimeOffset? CreateTime;
        public DateTimeOffset? UpdateTime;
    }

    [Preserve]
    internal sealed class Page<T>
    {
        public T[] Data = Array.Empty<T>();
        public string NextPageToken;
    }
}
