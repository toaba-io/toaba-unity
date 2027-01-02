using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using UnityEngine;

namespace Toaba.Tests
{
    public class MailboxTests
    {
        static readonly DateTimeOffset Now = new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

        sealed class News
        {
            public string Title = "";
            public int Gems;
        }

        sealed class Stored
        {
            public string Id;
            public string Type = "news";
            public object Payload = new { };
            public DateTimeOffset ExpireTime = Now.AddDays(30);
            public DateTimeOffset? ReadTime;
        }

        GameDataBackend backend;
        Foreground foreground;
        PlayersService players;
        MailboxService mailbox;
        double realtime;
        Dictionary<string, List<Stored>> stored; // by player, newest first
        bool failing;
        TaskCompletionSource<bool> listHeld;
        TaskCompletionSource<bool> changeHeld;
        volatile int listsHeld;
        volatile int changesHeld;
        int changes;
        List<string> arrived;

        [SetUp]
        public void SetUp()
        {
            stored = new Dictionary<string, List<Stored>> { ["pl_1"] = new List<Stored>(), ["pl_2"] = new List<Stored>() };
            failing = false;
            listHeld = changeHeld = null;
            listsHeld = changesHeld = 0;
            realtime = 1000;
            backend = new GameDataBackend { Mails = Answer };
            foreground = new Foreground();
            var client = backend.Launch(
                new MemoryStore(), api: new ApiClient("pk_test", backend.Server.Url, realtime: () => realtime));
            client.Clock.Set(Now, realtime, realtime);
            players = client.Players;
            client.Mailbox = mailbox = new MailboxService(players, client.Clock, foreground.Lifecycle);
            changes = 0;
            arrived = new List<string>();
            Mailbox.Changed += () => changes++;
            Mailbox.Arrived += mail => arrived.Add(mail.Id);
        }

        [TearDown]
        public void TearDown()
        {
            listHeld?.TrySetResult(true);
            changeHeld?.TrySetResult(true);
            backend.Dispose();
            foreground.Dispose();
        }

        List<Stored> Mine => stored["pl_1"];

        // The answer is what Toaba has when the request arrives.
        TestServer.Response Answer(TestServer.Request request)
        {
            if (failing)
                return TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            var mails = stored[backend.PlayerId];
            if (request.Path == GameDataBackend.MailsPath)
            {
                var page = GameDataBackend.Page(request, mails.Select(Row).ToList());
                page.After = listHeld?.Task;
                if (page.After != null)
                    listsHeld++;
                return page;
            }
            var id = request.Path.Split('/')[6];
            var mail = mails.Find(one => one.Id == id);
            TestServer.Response answer;
            if (mail == null)
                answer = TestServer.Response.NotFound();
            else if (request.Method == "DELETE")
            {
                mails.Remove(mail);
                answer = TestServer.Response.Text(204, "");
            }
            else
            {
                mail.ReadTime ??= Now;
                answer = TestServer.Response.Text(200, Json.Serialize(new { Data = Row(mail) }));
            }
            answer.After = changeHeld?.Task;
            if (answer.After != null)
                changesHeld++;
            return answer;
        }

        static object Row(Stored mail) =>
            new { mail.Id, mail.Type, mail.Payload, SendTime = Now.AddHours(-1), mail.ExpireTime, mail.ReadTime };

        void Sent(params string[] ids)
        {
            foreach (var id in ids)
                Mine.Insert(0, new Stored { Id = id });
        }

        async Task LoadedAsync(params string[] ids)
        {
            Sent(ids);
            await players.SignInAnonymouslyAsync();
            await Mailbox.LoadAsync();
            backend.Server.ClearRequests();
            changes = 0;
        }

        TestServer.Request[] Requests(string method = "GET") =>
            backend.Server.Requests.Where(request => request.Path.StartsWith(GameDataBackend.MailsPath) && request.Method == method).ToArray();

        static string[] Ids() => Mailbox.All.Select(mail => mail.Id).ToArray();

        static Mail Mail(string id) => Mailbox.All.Single(mail => mail.Id == id);

        static async Task Run(Func<Awaitable> call) => await call();

        // Reads again, as when the player returns to the game.
        async Task ReadAgainAsync()
        {
            foreground.Resume();
            await mailbox.ReadAgainAsync();
        }

        [Test]
        public async Task Loading_reads_every_page_newest_first()
        {
            Mine.Add(new Stored { Id = "c", Type = "gift", Payload = new { Title = "Hello", Gems = 5 } });
            Mine.Add(new Stored { Id = "b", ReadTime = Now });
            Mine.Add(new Stored { Id = "a" });
            await players.SignInAnonymouslyAsync();

            await Mailbox.LoadAsync();

            Assert.That((Mailbox.IsLoaded, Mailbox.UnreadCount, changes), Is.EqualTo((true, 2, 1)));
            Assert.That(Ids(), Is.EqualTo(new[] { "c", "b", "a" }));
            Assert.That(Mailbox.All.Select(mail => mail.IsRead), Is.EqualTo(new[] { false, true, false }));
            var gift = Mail("c");
            Assert.That((gift.Type, gift.SendTime, gift.ExpireTime), Is.EqualTo(("gift", Now.AddHours(-1), Now.AddDays(30))));
            Assert.That(arrived, Is.Empty);
            Assert.That(Requests().Select(request => ApiClient.ParseQuery(request.Target)["page_size"]), Is.EqualTo(new[] { "100", "100" }));
        }

        [Test]
        public async Task A_payload_reads_into_the_games_own_type()
        {
            Mine.Add(new Stored { Id = "a", Payload = new { Title = "Hello", Gems = 5, Later = true } });
            Mine.Add(new Stored { Id = "b", Payload = new { Gems = "many" } });
            await LoadedAsync();

            var news = Mail("a").Payload<News>();

            Assert.That((news.Title, news.Gems), Is.EqualTo(("Hello", 5)));
            Assert.That(Assert.Throws<ToabaException>(() => Mail("b").Payload<News>()).Code, Is.EqualTo(ErrorCodes.UnexpectedResponse));
        }

        [Test]
        public async Task Before_loading_reads_throw_and_loading_needs_a_player()
        {
            Assert.That(Mailbox.IsLoaded, Is.False);
            Assert.That(Assert.Throws<ToabaException>(() => _ = Mailbox.All).Code, Is.EqualTo(ErrorCodes.MailboxNotLoaded));
            Assert.That(Assert.Throws<ToabaException>(() => _ = Mailbox.UnreadCount).Code, Is.EqualTo(ErrorCodes.MailboxNotLoaded));

            var error = await Expect.Throws<ToabaException>(async () => await Mailbox.LoadAsync());

            Assert.That(error.Code, Is.EqualTo(ErrorCodes.NotSignedIn));
        }

        [Test]
        public async Task A_failed_load_can_be_tried_again()
        {
            Sent("a");
            failing = true;
            await players.SignInAnonymouslyAsync();

            await Expect.Throws<ToabaException>(async () => await Mailbox.LoadAsync());
            failing = false;
            await Mailbox.LoadAsync();

            Assert.That(Ids(), Is.EqualTo(new[] { "a" }));
        }

        [Test]
        public async Task New_mail_arrives_when_the_player_returns_oldest_first()
        {
            await LoadedAsync("a");
            var first = Mail("a");
            Sent("b", "c");
            Mine.Insert(0, new Stored { Id = "read elsewhere", ReadTime = Now });

            await ReadAgainAsync();

            Assert.That(Ids(), Is.EqualTo(new[] { "read elsewhere", "c", "b", "a" }));
            Assert.That(arrived, Is.EqualTo(new[] { "b", "c" }));
            Assert.That((Mail("a"), changes), Is.EqualTo((first, 1)));
        }

        [Test]
        public async Task A_read_that_finds_nothing_new_raises_nothing()
        {
            await LoadedAsync("a", "b");

            await ReadAgainAsync();

            Assert.That(Requests(), Is.Not.Empty);
            Assert.That((changes, arrived.Count), Is.EqualTo((0, 0)));
        }

        [Test]
        public async Task Withdrawn_mail_leaves()
        {
            await LoadedAsync("a", "b");
            Mine.RemoveAll(mail => mail.Id == "a");

            await ReadAgainAsync();

            Assert.That((Ids().Single(), changes), Is.EqualTo(("b", 1)));
        }

        [Test]
        public async Task Toaba_is_told_whether_the_game_has_the_focus()
        {
            await LoadedAsync("a");

            foreground.Lifecycle.Changed(false);
            await mailbox.ReadAgainAsync();
            await ReadAgainAsync();

            var told = Requests().Select(request => ApiClient.ParseQuery(request.Target)["focused"]).ToArray();
            Assert.That((told.First(), told.Last()), Is.EqualTo(("false", "true")));
        }

        [Test]
        public async Task Marking_shows_right_away_and_is_sent_once()
        {
            await LoadedAsync("a", "b");
            changeHeld = new TaskCompletionSource<bool>();

            var marking = Run(() => Mailbox.MarkReadAsync(Mail("a")));

            Assert.That((Mail("a").IsRead, Mailbox.UnreadCount, changes), Is.EqualTo((true, 1, 1)));
            changeHeld.SetResult(true);
            await marking;
            await Mailbox.MarkReadAsync(Mail("a"));
            var request = Requests("POST").Single();
            Assert.That(request.Path, Is.EqualTo(GameDataBackend.MailsPath + "/a/read"));
        }

        [Test]
        public async Task Deleting_shows_right_away()
        {
            await LoadedAsync("a", "b");
            changeHeld = new TaskCompletionSource<bool>();

            var deleting = Run(() => Mailbox.DeleteAsync(Mail("a")));

            Assert.That((Ids().Single(), Mailbox.UnreadCount, changes), Is.EqualTo(("b", 1, 1)));
            changeHeld.SetResult(true);
            await deleting;
            Assert.That(Requests("DELETE").Single().Path, Is.EqualTo(GameDataBackend.MailsPath + "/a"));
            Assert.That((Ids().Single(), changes, arrived.Count), Is.EqualTo(("b", 1, 0)));
        }

        [Test]
        public async Task A_failed_change_goes_back_and_throws()
        {
            await LoadedAsync("a", "b", "c");
            failing = true;

            foreach (var change in new Func<Awaitable>[] { () => Mailbox.MarkReadAsync(Mail("b")), () => Mailbox.DeleteAsync(Mail("b")) })
                Assert.That((await Expect.Throws<ToabaException>(async () => await change())).Status, Is.EqualTo(503));

            Assert.That(Ids(), Is.EqualTo(new[] { "c", "b", "a" }));
            Assert.That((Mail("b").IsRead, changes, arrived.Count), Is.EqualTo((false, 4, 0)));
        }

        [Test]
        public async Task Changing_mail_that_is_gone_removes_it_without_an_error()
        {
            await LoadedAsync("a", "b");
            var (a, b) = (Mail("a"), Mail("b"));
            Mine.Clear();

            await Mailbox.MarkReadAsync(a);
            await Mailbox.DeleteAsync(b);
            await Mailbox.DeleteAsync(b);

            Assert.That(Ids(), Is.Empty);
            Assert.That(Requests("DELETE"), Has.Length.EqualTo(1));
        }

        [Test]
        public async Task Deleting_mail_still_being_marked_keeps_it_deleted()
        {
            await LoadedAsync("a");
            var held = changeHeld = new TaskCompletionSource<bool>();
            var marking = Run(() => Mailbox.MarkReadAsync(Mail("a")));
            await Expect.Until(() => changesHeld == 1);
            changeHeld = new TaskCompletionSource<bool>();

            var deleting = Run(() => Mailbox.DeleteAsync(Mail("a")));
            Assert.That(Ids(), Is.Empty);
            held.SetResult(true);
            await marking;

            Assert.That(Ids(), Is.Empty);
            changeHeld.SetResult(true);
            await deleting;
            Assert.That((Ids().Length, changes), Is.EqualTo((0, 2)));
        }

        [Test]
        public async Task An_answer_from_before_a_change_doesnt_undo_it()
        {
            await LoadedAsync("a", "b");
            var held = listHeld = new TaskCompletionSource<bool>();
            var reading = mailbox.ReadAgainAsync();
            await Expect.Until(() => listsHeld == 1);

            await Mailbox.MarkReadAsync(Mail("a"));
            await Mailbox.DeleteAsync(Mail("b"));
            listHeld = null;
            held.SetResult(true);
            await reading;

            Assert.That((Ids().Single(), Mail("a").IsRead, changes, arrived.Count), Is.EqualTo(("a", true, 2, 0)));
            Assert.That(Requests(), Has.Length.EqualTo(2));
        }

        [Test]
        public async Task Mail_sent_during_a_read_is_found_by_asking_again()
        {
            await LoadedAsync("a");
            var held = listHeld = new TaskCompletionSource<bool>();
            var reading = mailbox.ReadAgainAsync();
            await Expect.Until(() => listsHeld == 1);

            Sent("b");
            listHeld = null;
            var again = mailbox.ReadAgainAsync();
            held.SetResult(true);
            await reading;
            await again;

            Assert.That(Ids(), Is.EqualTo(new[] { "b", "a" }));
        }

        [Test]
        public async Task Expired_mail_leaves_on_time()
        {
            Mine.Add(new Stored { Id = "long" });
            Mine.Add(new Stored { Id = "short", ExpireTime = Now.AddMinutes(1) });
            await LoadedAsync();

            realtime += 59;
            mailbox.Poll();
            Assert.That((Mailbox.All.Count, changes), Is.EqualTo((2, 0)));
            realtime += 1;
            mailbox.Poll();
            mailbox.Poll();

            Assert.That((Ids().Single(), changes), Is.EqualTo(("long", 1)));
        }

        [Test]
        public async Task Signing_out_clears_the_mail_and_the_next_players_loads_by_itself()
        {
            stored["pl_2"].Add(new Stored { Id = "theirs" });
            await LoadedAsync("mine");

            await players.SignOutAsync();

            Assert.That((Mailbox.IsLoaded, changes), Is.EqualTo((false, 1)));
            backend.PlayerId = "pl_2";
            await players.SignInAnonymouslyAsync();
            await Expect.Until(() => Mailbox.IsLoaded);
            Assert.That((Ids().Single(), arrived.Count), Is.EqualTo(("theirs", 0)));
        }

        [Test]
        public async Task A_read_for_a_player_who_left_is_dropped()
        {
            stored["pl_2"].Add(new Stored { Id = "theirs" });
            await LoadedAsync("mine");
            var held = listHeld = new TaskCompletionSource<bool>();
            var reading = mailbox.ReadAgainAsync();
            await Expect.Until(() => listsHeld == 1);
            listHeld = null;

            await SwitchPlayerAsync();
            held.SetResult(true);
            await reading;

            Assert.That((Ids().Single(), arrived.Count), Is.EqualTo(("theirs", 0)));
        }

        // Mail to a whole game has the same ID for every player.
        [Test]
        public async Task A_change_by_a_player_who_left_doesnt_reach_the_next_players_mail()
        {
            stored["pl_2"].Add(new Stored { Id = "news" });
            await LoadedAsync("news");
            var held = changeHeld = new TaskCompletionSource<bool>();
            var marking = Run(() => Mailbox.MarkReadAsync(Mail("news")));
            await Expect.Until(() => changesHeld == 1);
            changeHeld = null;

            await SwitchPlayerAsync();
            held.SetResult(true);
            await marking;

            Assert.That(Mail("news").IsRead, Is.False);
        }

        async Task SwitchPlayerAsync()
        {
            await players.SignOutAsync();
            backend.PlayerId = "pl_2";
            await players.SignInAnonymouslyAsync();
            await Mailbox.LoadAsync();
        }

        [Test]
        public async Task Reading_again_loads_mail_whose_first_load_failed()
        {
            await players.SignInAnonymouslyAsync();
            failing = true;
            await Expect.Throws<ToabaException>(async () => await mailbox.LoadAsync());
            await Expect.Throws<ToabaException>(async () => await mailbox.ReadAgainAsync());

            failing = false;
            await mailbox.ReadAgainAsync();

            Assert.That(mailbox.IsLoaded, Is.True);
        }
    }
}
