using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using Toaba.Http;

namespace Toaba.Tests
{
    public class LiveUpdatesTests
    {
        const string Changed = "toaba.mailbox.changed";
        static readonly DateTimeOffset Now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

        sealed class FakeSocket : ILiveSocket
        {
            public readonly Queue<string> Incoming = new Queue<string>();
            public readonly List<string> Sent = new List<string>();
            public JObject Hello;
            public string Url;
            public bool IsClosed;

            public bool Ended { get; set; }

            public bool TryReceive(out string text) => Incoming.TryDequeue(out text);

            public void Send(string text) => Sent.Add(text);

            public void Close() => IsClosed = true;
        }

        GameDataBackend backend;
        Foreground foreground;
        PlayersService players;
        LiveUpdates live;
        List<FakeSocket> sockets;
        TestServer.Response ticket;
        double realtime;
        int reads;
        Exception failure;

        [SetUp]
        public void SetUp()
        {
            realtime = 1000;
            reads = 0;
            failure = null;
            sockets = new List<FakeSocket>();
            ticket = TestServer.Response.Text(201, "{\"data\":{\"ticket\":\"t_1\",\"url\":\"wss://push.test/v1/connect\",\"reconnect_min_seconds\":5,\"reconnect_max_seconds\":20,\"failing_reconnect_max_seconds\":300}}");
            backend = new GameDataBackend { Tickets = () => ticket };
            foreground = new Foreground();
            var api = new ApiClient("pk_test", backend.Server.Url, realtime: () => realtime);
            var client = backend.Launch(new MemoryStore(), api: api);
            client.Clock.Set(Now, realtime, realtime);
            players = client.Players;
            live = new LiveUpdates(players, api, () => client.Clock, foreground.Lifecycle, (url, hello) =>
            {
                sockets.Add(new FakeSocket { Url = url, Hello = JObject.Parse(hello) });
                return sockets.Last();
            });
        }

        [TearDown]
        public void TearDown()
        {
            backend.Dispose();
            foreground.Dispose();
        }

        FakeSocket Socket => sockets.Last();

        int Tickets => TicketRequests().Length;

        TestServer.Request[] TicketRequests() =>
            backend.Server.Requests.Where(request => request.Path == LiveUpdates.TicketsPath).ToArray();

        Task ReadAsync()
        {
            reads++;
            return failure == null ? Task.CompletedTask : Task.FromException(failure);
        }

        void Receive(params string[] messages)
        {
            foreach (var message in messages)
                Socket.Incoming.Enqueue(message);
            live.Poll();
        }

        void Pass(double seconds)
        {
            realtime += seconds;
            live.Poll();
        }

        async Task OpenedAsync(int count) => await Expect.Until(() =>
        {
            live.Poll();
            return sockets.Count == count;
        });

        async Task ConnectedAsync()
        {
            live.Follow(Changed, ReadAsync);
            await players.SignInAnonymouslyAsync();
            await OpenedAsync(1);
            Receive("{\"type\":\"welcome\",\"ping_seconds\":25,\"ping_timeout_seconds\":8}");
            live.Poll();
            reads = 0;
        }

        static string Signal(string name = Changed, int spread = 0) =>
            $"{{\"type\":\"signal\",\"event\":\"{name}\",\"payload\":{{}},\"spread_seconds\":{spread}}}";

        [Test]
        public async Task A_signed_in_player_is_connected_once_a_service_follows()
        {
            await players.SignInAnonymouslyAsync();
            live.Poll();
            Assert.That(Tickets, Is.Zero);

            live.Follow(Changed, ReadAsync);
            await OpenedAsync(1);

            Assert.That(Socket.Url, Is.EqualTo("wss://push.test/v1/connect"));
            Assert.That(((string)Socket.Hello["type"], (int)Socket.Hello["protocol"], (string)Socket.Hello["ticket"]), Is.EqualTo(("hello", 1, "t_1")));
            Assert.That(Socket.Hello.ContainsKey("last_seen_time"), Is.False);
            var request = TicketRequests().Single();
            Assert.That((request.Method, request.Body), Is.EqualTo(("POST", "")));

            Receive("{\"type\":\"welcome\"}");
            Assert.That((live.IsConnected, reads), Is.EqualTo((true, 1)));
        }

        [Test]
        public async Task A_signal_has_only_its_service_read_again()
        {
            await ConnectedAsync();

            Receive(Signal("toaba.later.changed"));
            Assert.That(reads, Is.Zero);
            Receive(Signal());
            Assert.That(reads, Is.EqualTo(1));
            Pass(10);
            Assert.That(reads, Is.EqualTo(1));
        }

        [Test]
        public async Task Signals_that_wait_for_their_moment_cause_one_read()
        {
            await ConnectedAsync();

            Receive(Signal(spread: 1000), Signal(spread: 1000));
            Assert.That(reads, Is.Zero);
            for (var second = 0; second < 1000; second += 25)
            {
                Receive(LiveMessage.Ping);
                Pass(25);
            }

            Assert.That(reads, Is.EqualTo(1));
        }

        [Test]
        public async Task A_failed_read_is_tried_again_while_connected()
        {
            await ConnectedAsync();
            failure = new ToabaException(ErrorCodes.NetworkError, "offline");

            Receive(Signal());
            Pass(5);
            Assert.That(reads, Is.EqualTo(2));
            failure = null;
            Pass(10);
            Pass(10);

            Assert.That(reads, Is.EqualTo(3));
        }

        [Test]
        public async Task A_welcome_without_a_refresh_reads_only_what_failed()
        {
            await ConnectedAsync();
            failure = new ToabaException(ErrorCodes.NetworkError, "offline");
            Receive(Signal());
            foreach (var expected in new[] { 1, 0 })
            {
                Socket.Ended = true;
                live.Poll();
                Pass(20);
                await OpenedAsync(sockets.Count + 1);
                (failure, reads) = (null, 0);
                Receive("{\"type\":\"welcome\",\"refresh\":false}");
                Assert.That(reads, Is.EqualTo(expected));
            }
        }

        [Test]
        public async Task A_lost_connection_is_replaced_and_everything_read_again()
        {
            await ConnectedAsync();
            realtime += 20;
            Receive(LiveMessage.Ping);
            realtime += 5;

            Socket.Ended = true;
            live.Poll();
            Assert.That((live.IsConnected, Socket.IsClosed), Is.EqualTo((false, true)));
            Pass(20);
            await OpenedAsync(2);
            Receive("{\"type\":\"welcome\"}");

            Assert.That((Tickets, reads), Is.EqualTo((2, 1)));
            Assert.That(Json.Time((string)Socket.Hello["last_seen_time"]), Is.EqualTo(Now.AddSeconds(20)));
        }

        [Test]
        public async Task Messages_from_before_the_end_still_count()
        {
            await ConnectedAsync();

            Socket.Ended = true;
            Receive(Signal(), "{\"type\":\"goodbye\",\"reason\":\"banned\",\"action\":\"stop\"}");
            Pass(1000);

            Assert.That((reads, Tickets), Is.EqualTo((1, 1)));
        }

        [Test]
        public async Task Coming_back_to_the_game_sends_a_ping()
        {
            await ConnectedAsync();

            foreground.Resume();

            Assert.That(Socket.Sent, Is.EqualTo(new[] { LiveMessage.Ping }));
        }

        [Test]
        public async Task A_connection_that_lived_on_while_the_game_stood_still_is_kept()
        {
            await ConnectedAsync();

            realtime += 600;
            Socket.Incoming.Enqueue(LiveMessage.Ping);
            Socket.Incoming.Enqueue(Signal());
            foreground.Resume();
            live.Poll();

            Assert.That((Socket.IsClosed, Tickets, reads), Is.EqualTo((false, 1, 1)));
            Assert.That(Socket.Sent, Is.EqualTo(new[] { LiveMessage.Ping }));
        }

        [Test]
        public async Task The_client_has_mail_and_status_read_again_and_stops_polling()
        {
            using var server = new LiveServer();
            var usual = backend.Server.Respond;
            backend.Server.Respond = request => request.Path.EndsWith("/status")
                ? TestServer.Response.Text(200, "{\"data\":{\"server_time\":\"2027-01-02T12:00:00Z\"}}")
                : usual(request);
            backend.Mails = _ => TestServer.Response.Text(200, "{\"data\":[],\"next_page_token\":\"\"}");
            backend.Tickets = () => TestServer.Response.Text(201, $"{{\"data\":{{\"ticket\":\"t_1\",\"url\":\"{server.Url}\"}}}}");
            var api = new ApiClient("pk_test", backend.Server.Url, realtime: () => realtime);
            var client = new ToabaClient("app_1", api, new MemoryStore(), lifecycle: foreground.Lifecycle);
            int Requests(string end) => backend.Server.Requests.Count(request => request.Path.EndsWith(end));
            async Task ReadAsync(int mails, int statuses) => await Expect.Until(() =>
            {
                foreground.Lifecycle.Update();
                return (Requests("/mails"), Requests("/status")) == (mails, statuses);
            });
            await client.Players.SignInAnonymouslyAsync();
            await client.Mailbox.LoadAsync();
            await ReadAsync(1, 1);
            await Expect.Until(() =>
            {
                foreground.Lifecycle.Update();
                return server.Received.Count == 1;
            });

            server.Send("{\"type\":\"welcome\"}");
            await ReadAsync(2, 2);
            server.Send(Signal("toaba.mailbox.changed"));
            await ReadAsync(3, 2);
            server.Send(Signal("toaba.status.changed"));
            await ReadAsync(3, 3);
            await Expect.Until(() => !client.Status.Syncing);

            for (var at = 0; at < 400; at += 20)
            {
                realtime += 20;
                server.Send(LiveMessage.Ping);
                var pongs = server.Received.Count;
                await Expect.Until(() => server.Received.Count > pongs);
                foreground.Lifecycle.Update();
            }
            Assert.That(Requests("/status"), Is.EqualTo(3));
        }

        [Test]
        public async Task Signing_out_closes_the_connection_and_the_next_player_gets_their_own()
        {
            await ConnectedAsync();
            var first = Socket;

            await players.SignOutAsync();
            live.Poll();
            Assert.That((first.IsClosed, live.IsConnected), Is.EqualTo((true, false)));
            backend.PlayerId = "pl_2";
            await players.SignInAnonymouslyAsync();
            await OpenedAsync(2);

            Assert.That(Socket.Hello.ContainsKey("last_seen_time"), Is.False);
        }

        [Test]
        public async Task A_refused_ticket_is_asked_for_again()
        {
            live.Follow(Changed, ReadAsync);
            var on = ticket;
            ticket = TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            await players.SignInAnonymouslyAsync();
            live.Poll();
            await Expect.Until(() => Tickets == 1);
            await Task.Delay(100);
            live.Poll();
            Assert.That(sockets, Is.Empty);

            ticket = on;
            realtime += 300;
            await OpenedAsync(1);
        }

        [Test]
        public async Task A_goodbye_about_the_session_asks_toaba_and_keeps_the_player()
        {
            await ConnectedAsync();

            Receive("{\"type\":\"goodbye\",\"reason\":\"signed_out\",\"action\":\"stop\"}");

            await Expect.Until(() => backend.Server.Requests.Any(request => request.Path == PlayersService.RefreshPath));
            Assert.That(players.IsSignedIn, Is.True);
        }

        [Test]
        public async Task The_real_socket_greets_answers_pings_by_itself_and_closes()
        {
            using var server = new LiveServer();
            var socket = LiveSocket.Open(server.Url, "{\"type\":\"hello\"}");
            await Expect.Until(() => server.Received.Count == 1);

            server.Send(LiveMessage.Ping);
            await Expect.Until(() => server.Received.Count == 2);
            Assert.That(server.Received, Is.EqualTo(new[] { "{\"type\":\"hello\"}", LiveMessage.Pong }));

            var signal = Signal(new string('a', 5000));
            server.Send(signal);
            var received = new List<string>();
            await Expect.Until(() =>
            {
                while (socket.TryReceive(out var text))
                    received.Add(text);
                return received.Count == 2;
            });
            Assert.That(received, Is.EqualTo(new[] { LiveMessage.Ping, signal }));
            Assert.That(socket.Ended, Is.False);

            socket.Close();
            await Expect.Until(() => socket.Ended && server.CloseCode == 1000);
        }

        [Test]
        public async Task The_real_socket_ends_when_toaba_closes_it_or_isnt_there()
        {
            using var server = new LiveServer();
            var socket = LiveSocket.Open(server.Url, "{}");
            server.Close();
            await Expect.Until(() => socket.Ended);

            foreach (var url in new[] { "ws://127.0.0.1:1/v1/connect", "not an address" })
            {
                var refused = LiveSocket.Open(url, "{}");
                await Expect.Until(() => refused.Ended);
            }
        }
    }
}
