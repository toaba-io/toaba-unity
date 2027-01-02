using System;

namespace Toaba
{
    /// <summary>The rules of the live connection, as a function of what happened and when.</summary>
    internal static class LiveConnection
    {
        const double ConnectSeconds = 15;
        const double StableSeconds = 30;

        /// <summary>Whether <see cref="LiveEvent.TimeUp"/> happened. Cheap enough for every frame.</summary>
        public static bool IsTimeUp(LiveState state, double now, DateTimeOffset? utcNow) =>
            now >= state.Deadline || state.StoppedUntil <= utcNow;

        /// <param name="random">From 0 to 1. Spreads out games that would otherwise return at the same moment.</param>
        /// <returns>The action is null when there is nothing to do.</returns>
        public static (LiveState State, LiveAction Action) Next(LiveState state, LiveEvent happened, double now, double random) =>
            (state.Phase, happened) switch
            {
                (_, LiveEvent.SignedOut) => (Fresh(state), null),
                (_, LiveEvent.SignedIn) => Try(Fresh(state)),

                (LivePhase.Waiting, LiveEvent.TimeUp or LiveEvent.Returned) => Try(state),
                (LivePhase.Stopped, LiveEvent.TimeUp) => Try(Fresh(state)),

                (_, LiveEvent.TicketAnswer late) when late.Attempt != state.Attempt => (state, null),
                (LivePhase.GettingTicket, LiveEvent.TicketGiven given) => (
                    state with { Phase = LivePhase.Connecting, Deadline = now + ConnectSeconds, Waits = given.Waits },
                    new LiveAction.Open(given.Url, given.Ticket)),
                (LivePhase.GettingTicket, LiveEvent.TicketFailed) when state.ReturnedMeanwhile => Try(Settled(state, "ticket", now)),
                (LivePhase.GettingTicket, LiveEvent.TicketFailed) => Lost(state, "ticket", now, random),
                (LivePhase.GettingTicket, LiveEvent.Returned) => (state with { ReturnedMeanwhile = true }, null),

                (LivePhase.Connecting, LiveEvent.Welcome welcome) => (
                    Alive(
                        state with
                        {
                            Phase = LivePhase.Connected,
                            ConnectedAt = now,
                            PingSeconds = welcome.PingSeconds,
                            PingTimeoutSeconds = welcome.PingTimeoutSeconds,
                        }, now),
                    new LiveAction.Refresh(welcome.Refresh, welcome.SpreadSeconds)),
                (LivePhase.Connecting, LiveEvent.Closed) => Lost(state, "refused", now, random),

                // A connection lost while the player was away is the device's doing, so there is no need to wait.
                (LivePhase.Connected, LiveEvent.TimeUp or LiveEvent.Closed) when state.Checking => Try(Settled(state, "closed", now)),
                (LivePhase.Connected, LiveEvent.Returned) when now >= state.Deadline => Try(Settled(state, "closed", now)),
                (LivePhase.Connected, LiveEvent.Returned) => (
                    state with { Checking = true, Deadline = Math.Min(state.Deadline, now + state.PingTimeoutSeconds) }, new LiveAction.Ping()),
                (LivePhase.Connected, LiveEvent.Signal signal) => (
                    Alive(state, now), new LiveAction.PassOn(signal.Name, signal.SpreadSeconds)),
                (LivePhase.Connected, LiveEvent.Heard) => (Alive(state, now), null),
                (LivePhase.Connected, LiveEvent.Closed) => Lost(state, "closed", now, random),

                (LivePhase.Connecting or LivePhase.Connected, LiveEvent.TimeUp) => Lost(state, "timeout", now, random),
                (LivePhase.Connecting or LivePhase.Connected, LiveEvent.Goodbye { Stop: true } goodbye) => (
                    Fresh(state) with { Phase = LivePhase.Stopped, StoppedUntil = goodbye.Until },
                    // Only Toaba's sign-in service decides that a player is signed out: a guest would lose the account.
                    goodbye.Reason is "signed_out" or "replaced" or "account_deleted" ? new LiveAction.CheckSession() : null),
                (LivePhase.Connecting or LivePhase.Connected, LiveEvent.Goodbye goodbye) =>
                    Lost(state, goodbye.Reason, now, random, goodbye.SpreadSeconds),

                _ => (state, null),
            };

        static (LiveState, LiveAction) Try(LiveState state)
        {
            var next = state with
            {
                Phase = LivePhase.GettingTicket,
                Deadline = double.PositiveInfinity,
                Attempt = state.Attempt + 1,
                ReturnedMeanwhile = false,
            };
            return (next, new LiveAction.GetTicket(
                next.Attempt, state.FailedTries, LiveWaits.Many(state.FailedTries) ? state.LastError : null));
        }

        static (LiveState, LiveAction) Lost(LiveState state, string error, double now, double random, double? longest = null)
        {
            var settled = Settled(state, error, now);
            var wait = (longest ?? settled.Waits.After(settled.FailedTries)) * random;
            return (settled with { Phase = LivePhase.Waiting, Deadline = now + wait }, null);
        }

        static LiveState Settled(LiveState state, string error, double now) => state with
        {
            LastError = error,
            FailedTries = state.Phase == LivePhase.Connected && now - state.ConnectedAt >= StableSeconds ? 0 : state.FailedTries + 1,
        };

        static LiveState Alive(LiveState state, double now) =>
            state with { Checking = false, Deadline = now + state.PingSeconds + state.PingTimeoutSeconds };

        static LiveState Fresh(LiveState state) => new LiveState { Attempt = state.Attempt, Waits = state.Waits };
    }
}
