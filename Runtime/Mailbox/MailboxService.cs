using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    internal sealed class MailboxService
    {
        const string Path = "/v1/mailbox/players/me/mails";
        const string PageSize = "100";

        readonly PlayersService players;
        readonly ClockService clock;
        readonly AppLifecycle lifecycle;
        readonly SharedTask loading;
        readonly SharedTask reading;
        MailboxSnapshot snapshot;
        string owner;
        int generation;
        bool following;
        bool outdated; // whether the read under way may have missed something

        public bool IsLoaded => snapshot != null;

        public event Action Changed;

        public event Action<Mail> Arrived;

        internal MailboxSnapshot Snapshot => snapshot
            ?? throw new ToabaException(ErrorCodes.MailboxNotLoaded, "The player's mail isn't loaded: await Toaba.Mailbox.LoadAsync() first.");

        internal MailboxService(PlayersService players, ClockService clock, AppLifecycle lifecycle)
        {
            this.players = players;
            this.clock = clock;
            this.lifecycle = lifecycle;
            loading = new SharedTask(LoadOnceAsync, keepSuccess: true);
            reading = new SharedTask(ReadOnceAsync);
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
            if (lifecycle == null)
                return;
            lifecycle.Updated += Poll;
            lifecycle.Resumed += () =>
            {
                if (IsLoaded)
                    SharedTask.RunInBackground(ReadAgainAsync);
                else if (following && players.IsSignedIn)
                    LoadInBackground();
            };
        }

        /// <summary>
        /// Loads the signed-in player's mail. Call it once, after sign-in at launch. Calling it again joins a load in
        /// progress and throws its error, such as the one that starts when another player signs in.
        /// </summary>
        /// <exception cref="ToabaException">
        /// <c>network_error</c>: the mail couldn't be read. <c>not_signed_in</c>: no player is signed in.
        /// </exception>
        public async Awaitable LoadAsync(CancellationToken cancellation = default) => await loading.RunAsync(cancellation);

        /// <summary>
        /// Marks the mail as read on all the player's devices. It shows right away, and goes back if the call fails.
        /// </summary>
        /// <exception cref="ToabaException">
        /// <c>mailbox_not_loaded</c> before <see cref="LoadAsync"/> completes, or why the call failed, such as
        /// <c>network_error</c>.
        /// </exception>
        public async Awaitable MarkReadAsync(Mail mail, CancellationToken cancellation = default)
        {
            if (Snapshot.Find(mail.Id) is { IsRead: false } unread)
                await ChangeAsync("POST", "/read", new MailChange(mail.Id, unread.AsRead()), cancellation);
        }

        /// <summary>Deletes the mail for this player. It leaves right away, and comes back if the call fails.</summary>
        /// <exception cref="ToabaException">
        /// <c>mailbox_not_loaded</c> before <see cref="LoadAsync"/> completes, or why the call failed, such as
        /// <c>network_error</c>.
        /// </exception>
        public async Awaitable DeleteAsync(Mail mail, CancellationToken cancellation = default)
        {
            if (Snapshot.Find(mail.Id) != null)
                await ChangeAsync("DELETE", "", new MailChange(mail.Id, null), cancellation);
        }

        /// <summary>Reads the mail after a load or read in progress, which may be from before a change.</summary>
        internal async Task ReadAgainAsync()
        {
            outdated = true;
            if (loading.Running)
                await loading.RunAsync();
            if (IsLoaded)
                await reading.RunAsync();
        }

        internal void Poll()
        {
            if (snapshot?.NextExpiry is { } next && clock.TryGetUtcNow(out var now) && now >= next)
                Use(snapshot);
        }

        async Task LoadOnceAsync()
        {
            owner = await players.SignedInPlayerAsync();
            following = true;
            var start = generation;
            var mails = await ListAsync();
            if (start != generation)
                throw new ToabaException(ErrorCodes.NetworkError, "The player changed before their mail was loaded.");
            Use(new MailboxSnapshot(mails));
        }

        async Task ReadOnceAsync()
        {
            var start = generation;
            List<Mail> mails;
            do
            {
                outdated = false;
                mails = await ListAsync();
                if (start != generation)
                    return;
            } while (outdated);
            var before = snapshot;
            var after = Use(before.With(mails));
            foreach (var mail in after.NewSince(before))
                Events.Raise(Arrived, mail);
        }

        async Task ChangeAsync(string method, string action, MailChange change, CancellationToken cancellation)
        {
            var start = generation;

            void Finish(Func<MailboxSnapshot, MailboxSnapshot> finished)
            {
                outdated = true;
                if (start == generation)
                    Use(finished(snapshot));
            }

            Use(snapshot.Asked(change));
            try
            {
                await players.SendAuthorizedAsync(method, $"{Path}/{Uri.EscapeDataString(change.Id)}{action}", null, cancellation);
                Finish(held => held.Answered(change, change.Result));
            }
            catch (ToabaException error) when (error.Code == ErrorCodes.NotFound)
            {
                Finish(held => held.Answered(change, null));
            }
            catch
            {
                Finish(held => held.Failed(change));
                throw;
            }
        }

        MailboxSnapshot Use(MailboxSnapshot next)
        {
            var before = snapshot;
            if (clock.TryGetUtcNow(out var now))
                next = next.At(now);
            snapshot = next;
            if (before == null || !next.All.SequenceEqual(before.All))
                Events.Raise(Changed);
            return next;
        }

        void Clear()
        {
            var wasLoaded = IsLoaded;
            generation++;
            snapshot = null;
            owner = null;
            loading.Forget();
            reading.Forget();
            if (wasLoaded)
                Events.Raise(Changed);
        }

        void LoadInBackground() => SharedTask.RunInBackground(() => loading.RunAsync());

        // Tells whether the game has the focus: only then has the player seen the mail.
        Task<List<Mail>> ListAsync() => players.ListAsync<Mail>(
            Path, ("page_size", PageSize), ("focused", lifecycle?.InForeground == false ? "false" : "true"));
    }
}
