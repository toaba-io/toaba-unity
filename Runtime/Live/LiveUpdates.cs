using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Toaba.Http;
using UnityEngine;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>
    /// Keeps the signed-in player connected to Toaba, and has the services read again what Toaba says has changed.
    /// Connects once a service asks for it. Without a connection, the services work as they do by themselves.
    /// </summary>
    internal sealed class LiveUpdates
    {
        internal const string TicketsPath = "/v1/push/players/me/tickets";
        const double NetworkSeconds = 1;

        sealed class Reader
        {
            public string Signal;
            public Func<Task> ReadAsync;
            public double Due = double.PositiveInfinity;
            public int Failures;
        }

        readonly PlayersService players;
        readonly ApiClient api;
        readonly Func<ClockService> clock;
        readonly Func<string, string, ILiveSocket> open;
        readonly List<Reader> readers = new List<Reader>();
        readonly System.Random random = new System.Random();
        LiveState state = new LiveState();
        ILiveSocket socket;
        string player;
        string channel;
        NetworkReachability network;
        double networkDue;
        DateTimeOffset? lastSeen;

        public LiveUpdates(
            PlayersService players, ApiClient api, Func<ClockService> clock, AppLifecycle lifecycle, Func<string, string, ILiveSocket> open = null)
        {
            this.players = players;
            this.api = api;
            this.clock = clock;
            this.open = open ?? LiveSocket.Open;
            network = Application.internetReachability;
            lifecycle.Updated += Poll;
            lifecycle.Resumed += () =>
            {
                // First, as what arrived while the game stood still shows that the connection lives.
                Receive();
                Happened(new LiveEvent.Returned());
            };
            // Without it, a connection would outlive Play Mode.
            lifecycle.Destroyed += () => Happened(new LiveEvent.SignedOut());
        }

        internal bool IsConnected => state.Phase == LivePhase.Connected;

        /// <summary>
        /// Calls <paramref name="readAsync"/> after each signal, and after each time without a connection. It has to start
        /// a new read even while one is under way, and throw when it fails: it's then called again.
        /// </summary>
        public void Follow(string signal, Func<Task> readAsync) => readers.Add(new Reader { Signal = signal, ReadAsync = readAsync });

        internal void Poll()
        {
            if (readers.Count == 0)
                return;
            FollowPlayer();
            // First, so that what arrived during a long frame counts.
            Receive();
            FollowNetwork();
            if (LiveConnection.IsTimeUp(state, api.Realtime, UtcNow))
                Happened(new LiveEvent.TimeUp());
            // By index: reading can make the game use another service, which then follows too.
            for (var i = 0; i < readers.Count; i++)
                if (api.Realtime >= readers[i].Due)
                    Read(readers[i]);
        }

        DateTimeOffset? UtcNow => clock()?.TryGetUtcNow(out var now) == true ? now : (DateTimeOffset?)null;

        // A ticket names one player on one channel.
        void FollowPlayer()
        {
            if (player == players.PlayerId && channel == players.Channel)
                return;
            (player, channel) = (players.PlayerId, players.Channel);
            lastSeen = null;
            Happened(player == null ? new LiveEvent.SignedOut() : (LiveEvent)new LiveEvent.SignedIn());
        }

        void FollowNetwork()
        {
            if (api.Realtime < networkDue)
                return;
            networkDue = api.Realtime + NetworkSeconds;
            if (network == Application.internetReachability)
                return;
            network = Application.internetReachability;
            if (network != NetworkReachability.NotReachable)
                Happened(new LiveEvent.Returned());
        }

        void Receive()
        {
            var current = socket;
            if (current == null)
                return;
            // Read before the messages, so that none is left behind.
            var ended = current.Ended;
            while (socket == current && current.TryReceive(out var text))
            {
                lastSeen = UtcNow ?? lastSeen;
                Happened(LiveMessage.Read(text));
            }
            if (ended && socket == current)
                Happened(new LiveEvent.Closed());
        }

        void Happened(LiveEvent happened)
        {
            LiveAction action;
            (state, action) = LiveConnection.Next(state, happened, api.Realtime, random.NextDouble());
            if (state.Phase is not (LivePhase.Connecting or LivePhase.Connected))
            {
                socket?.Close();
                socket = null;
            }
            Do(action);
        }

        void Do(LiveAction action)
        {
            switch (action)
            {
                case LiveAction.GetTicket ask:
                    SharedTask.RunInBackground(() => GetTicketAsync(ask));
                    break;
                case LiveAction.Open connect:
                    socket = open(
                        connect.Url, LiveMessage.Hello(connect.Ticket, Application.version, ClientContext.PlatformName(), lastSeen));
                    break;
                case LiveAction.Ping:
                    socket?.Send(LiveMessage.Ping);
                    break;
                case LiveAction.Refresh refresh:
                    foreach (var reader in readers)
                        if (refresh.Everything || reader.Failures > 0)
                            ReadSoon(reader, refresh.SpreadSeconds);
                    break;
                case LiveAction.PassOn signal:
                    foreach (var reader in readers)
                        if (reader.Signal == signal.Signal)
                            ReadSoon(reader, signal.SpreadSeconds);
                    break;
                case LiveAction.CheckSession:
                    players.CheckSession();
                    break;
            }
        }

        void ReadSoon(Reader reader, double spread) =>
            reader.Due = Math.Min(reader.Due, api.Realtime + spread * random.NextDouble());

        void Read(Reader reader) => SharedTask.RunInBackground(() => ReadAsync(reader));

        // Without a connection, the next one has what failed read again.
        async Task ReadAsync(Reader reader)
        {
            reader.Due = double.PositiveInfinity;
            try
            {
                await reader.ReadAsync();
                reader.Failures = 0;
            }
            catch (ToabaException)
            {
                reader.Failures++;
                if (IsConnected)
                    ReadSoon(reader, state.Waits.After(reader.Failures - 1));
            }
        }

        async Task GetTicketAsync(LiveAction.GetTicket ask)
        {
            LiveEvent answer;
            try
            {
                var body = ask.LastError == null ? null : new { ask.FailedTries, ask.LastError };
                var ticket = (await players.SendAuthorizedAsync("POST", TicketsPath, body, CancellationToken.None)).Data<Ticket>()
                    ?? throw new ToabaException(ErrorCodes.UnexpectedResponse, "Toaba's answer had no ticket.");
                answer = new LiveEvent.TicketGiven(
                    ask.Attempt, ticket.Value, ticket.Url,
                    new LiveWaits(ticket.ReconnectMinSeconds, ticket.ReconnectMaxSeconds, ticket.FailingReconnectMaxSeconds));
            }
            catch (ToabaException)
            {
                answer = new LiveEvent.TicketFailed(ask.Attempt);
            }
            Happened(answer);
        }

        [Preserve]
        sealed class Ticket
        {
            [Newtonsoft.Json.JsonProperty("ticket")]
            public string Value;
            public string Url;
            public double ReconnectMinSeconds = LiveWaits.Default.Min;
            public double ReconnectMaxSeconds = LiveWaits.Default.Max;
            public double FailingReconnectMaxSeconds = LiveWaits.Default.Failing;
        }
    }
}
