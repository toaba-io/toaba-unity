using System;

namespace Toaba
{
    internal enum LivePhase
    {
        SignedOut,
        Waiting,
        GettingTicket,
        Connecting,
        Connected,

        /// <summary>Toaba told the game to stay away.</summary>
        Stopped,
    }

    /// <summary>Where the live connection stands. Times are in ApiClient.Realtime seconds.</summary>
    internal sealed record LiveState
    {
        public LivePhase Phase { get; init; }

        /// <summary>When <see cref="Phase"/> ends by itself.</summary>
        public double Deadline { get; init; } = double.PositiveInfinity;

        /// <summary>When <see cref="LivePhase.Stopped"/> ends, in Toaba's time; null for not by itself.</summary>
        public DateTimeOffset? StoppedUntil { get; init; }

        /// <summary>Which ticket is asked for, so that the answer to an earlier request is told apart.</summary>
        public int Attempt { get; init; }

        /// <summary>Whether the player or the network came back during the request for a ticket.</summary>
        public bool ReturnedMeanwhile { get; init; }

        public int FailedTries { get; init; }

        public string LastError { get; init; }

        public LiveWaits Waits { get; init; } = LiveWaits.Default;

        public double ConnectedAt { get; init; }

        /// <summary>Whether the game waits for the answer to its own ping.</summary>
        public bool Checking { get; init; }

        public double PingSeconds { get; init; }

        public double PingTimeoutSeconds { get; init; }
    }

    /// <summary>The longest waits before a new try: the first, what it grows to, and after many failed ones.</summary>
    internal sealed record LiveWaits(double Min, double Max, double Failing)
    {
        public static readonly LiveWaits Default = new LiveWaits(5, 20, 300);

        const int ManyTries = 10;

        public double After(int failedTries) =>
            failedTries >= ManyTries ? Failing : Math.Min(Min * Math.Pow(2, failedTries), Max);

        public static bool Many(int failedTries) => failedTries >= ManyTries;
    }

    /// <summary>What happened to the live connection.</summary>
    internal abstract record LiveEvent
    {
        /// <summary>A player signed in, or moved to another channel.</summary>
        public sealed record SignedIn : LiveEvent;

        public sealed record SignedOut : LiveEvent;

        /// <summary>The phase reached its deadline.</summary>
        public sealed record TimeUp : LiveEvent;

        /// <summary>The player came back to the game, or the device changed network.</summary>
        public sealed record Returned : LiveEvent;

        public abstract record TicketAnswer(int Attempt) : LiveEvent;

        public sealed record TicketGiven(int Attempt, string Ticket, string Url, LiveWaits Waits) : TicketAnswer(Attempt);

        public sealed record TicketFailed(int Attempt) : TicketAnswer(Attempt);

        public sealed record Welcome(double PingSeconds, double PingTimeoutSeconds, bool Refresh, double SpreadSeconds) : LiveEvent;

        public sealed record Signal(string Name, double SpreadSeconds) : LiveEvent;

        public sealed record Goodbye(string Reason, bool Stop, double? SpreadSeconds, DateTimeOffset? Until) : LiveEvent;

        /// <summary>Any other message: a ping, a pong, or one this version doesn't know.</summary>
        public sealed record Heard : LiveEvent;

        public sealed record Closed : LiveEvent;
    }

    /// <summary>What to do about it. The socket is closed once the phase needs none.</summary>
    internal abstract record LiveAction
    {
        /// <summary>The error is null until many tries have failed.</summary>
        public sealed record GetTicket(int Attempt, int FailedTries, string LastError) : LiveAction;

        public sealed record Open(string Url, string Ticket) : LiveAction;

        public sealed record Ping : LiveAction;

        /// <summary>
        /// Reads again what may have changed while there was no connection: everything, or only what failed to be read.
        /// </summary>
        public sealed record Refresh(bool Everything, double SpreadSeconds) : LiveAction;

        public sealed record PassOn(string Signal, double SpreadSeconds) : LiveAction;

        /// <summary>Asks Toaba whether the player is still signed in.</summary>
        public sealed record CheckSession : LiveAction;
    }
}
