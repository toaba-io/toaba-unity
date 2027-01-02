using System;
using NUnit.Framework;

namespace Toaba.Tests
{
    public class LiveConnectionTests
    {
        static readonly LiveEvent Welcome = new LiveEvent.Welcome(25, 8, Refresh: true, SpreadSeconds: 10);
        static readonly LiveEvent TimeUp = new LiveEvent.TimeUp();
        static readonly LiveEvent Returned = new LiveEvent.Returned();
        static readonly LiveEvent Closed = new LiveEvent.Closed();
        static readonly LiveEvent Heard = new LiveEvent.Heard();

        LiveState state;
        double now;

        [SetUp]
        public void SetUp()
        {
            state = new LiveState();
            now = 1000;
        }

        // Half of the longest wait, unless a test says otherwise.
        string Do(LiveEvent happened, double random = 0.5)
        {
            LiveAction action;
            (state, action) = LiveConnection.Next(state, happened, now, random);
            return action?.GetType().Name ?? "";
        }

        LiveEvent Given() => new LiveEvent.TicketGiven(state.Attempt, "ticket", "wss://push.test", new LiveWaits(5, 20, 300));

        LiveEvent Failed() => new LiveEvent.TicketFailed(state.Attempt);

        static LiveEvent Goodbye(string reason, bool stop = false, double? spread = null, DateTimeOffset? until = null) =>
            new LiveEvent.Goodbye(reason, stop, spread, until);

        void Connect(double seconds = 0)
        {
            Do(new LiveEvent.SignedIn());
            Do(Given());
            Do(Welcome);
            now += seconds;
            if (seconds > 0)
                Do(Heard);
        }

        bool IsUp(DateTimeOffset? utcNow = null) => LiveConnection.IsTimeUp(state, now, utcNow);

        double Wait => state.Deadline - now;

        [Test]
        public void A_player_who_signs_in_is_connected_with_a_ticket()
        {
            Assert.That(Do(Returned), Is.Empty);
            Assert.That(Do(new LiveEvent.SignedIn()), Is.EqualTo("GetTicket"));
            Assert.That(Do(Given()), Is.EqualTo("Open"));
            Assert.That(Wait, Is.EqualTo(15));
            Assert.That(Do(Welcome), Is.EqualTo("Refresh"));
            Assert.That((state.Phase, Wait), Is.EqualTo((LivePhase.Connected, 33.0)));
        }

        [Test]
        public void Signing_out_closes_and_another_player_gets_a_connection_of_their_own()
        {
            Connect();
            Assert.That(Do(new LiveEvent.SignedIn()), Is.EqualTo("GetTicket"));
            Do(Given());
            Assert.That((Do(new LiveEvent.SignedOut()), state.Phase), Is.EqualTo(("", LivePhase.SignedOut)));
            Assert.That((Do(TimeUp), Do(Returned), IsUp()), Is.EqualTo(("", "", false)));
        }

        [Test]
        public void The_answer_to_an_earlier_ticket_request_is_ignored()
        {
            Do(new LiveEvent.SignedIn());
            var answers = new[] { Given(), Failed() };
            Do(new LiveEvent.SignedIn());

            foreach (var late in answers)
                Assert.That((Do(late), state.Phase), Is.EqualTo(("", LivePhase.GettingTicket)));
        }

        [Test]
        public void Waits_grow_with_each_failed_try_and_are_random()
        {
            Do(new LiveEvent.SignedIn());
            foreach (var longest in new[] { 10, 20, 20, 20, 20, 20, 20, 20, 20, 300, 300 })
            {
                Do(Failed(), random: 1);
                Assert.That((state.Phase, Wait), Is.EqualTo((LivePhase.Waiting, (double)longest)));
                Do(TimeUp);
            }
            Do(Failed(), random: 0.25);
            Assert.That(Wait, Is.EqualTo(75));
        }

        [Test]
        public void After_many_failed_tries_the_ticket_request_tells_the_last_error()
        {
            Do(new LiveEvent.SignedIn());
            LiveAction.GetTicket asked = null;
            for (var tries = 1; tries <= 10; tries++)
            {
                Do(Given());
                Do(Closed);
                asked = (LiveAction.GetTicket)LiveConnection.Next(state, TimeUp, now, 0).Action;
                Do(TimeUp);
                Assert.That(asked.LastError, Is.EqualTo(tries < 10 ? null : "refused"));
            }
            Assert.That(asked.FailedTries, Is.EqualTo(10));
        }

        [Test]
        public void A_lost_connection_is_a_failed_try_only_when_it_was_short()
        {
            Connect(seconds: 29);
            Do(Closed, random: 1);
            Assert.That((state.FailedTries, Wait), Is.EqualTo((1, 10.0)));

            Do(TimeUp);
            Do(Given());
            Do(Welcome);
            now += 30;
            Do(Closed, random: 1);
            Assert.That((state.FailedTries, Wait), Is.EqualTo((0, 5.0)));
        }

        [Test]
        public void No_welcome_in_time_is_a_failed_try()
        {
            Do(new LiveEvent.SignedIn());
            Do(Given());
            now += 14;
            Assert.That(IsUp(), Is.False);
            now += 1;
            Assert.That((IsUp(), Do(TimeUp), state.Phase, state.LastError), Is.EqualTo((true, "", LivePhase.Waiting, "timeout")));
        }

        [Test]
        public void Any_message_shows_the_connection_lives_and_silence_ends_it()
        {
            Connect();
            foreach (var message in new[] { Heard, new LiveEvent.Signal("toaba.mailbox.changed", 0), Heard })
            {
                now += 32;
                Assert.That(IsUp(), Is.False);
                Do(message);
            }
            now += 33;
            Assert.That((IsUp(), Do(TimeUp), state.Phase), Is.EqualTo((true, "", LivePhase.Waiting)));
        }

        [Test]
        public void Coming_back_checks_the_connection()
        {
            Connect(seconds: 60);
            Assert.That((Do(Returned), Wait), Is.EqualTo(("Ping", 8.0)));
            Assert.That((Do(Heard), Wait), Is.EqualTo(("", 33.0)));
        }

        [Test]
        public void A_connection_lost_while_away_is_replaced_at_once()
        {
            foreach (var (away, found) in new[] { (53, Returned), (20, Closed), (20, TimeUp) })
            {
                state = new LiveState();
                Connect(seconds: 60);
                now += away;
                var back = Do(Returned);
                Assert.That(found == Returned ? back : Do(found), Is.EqualTo("GetTicket"), $"{away} s, {found}");
            }
        }

        [Test]
        public void Coming_back_ends_a_wait()
        {
            Connect();
            Do(Closed);
            Assert.That(Do(Returned), Is.EqualTo("GetTicket"));
        }

        [Test]
        public void Coming_back_during_a_ticket_request_replaces_it_at_once_when_it_fails()
        {
            Do(new LiveEvent.SignedIn());
            Assert.That(Do(Returned), Is.Empty);
            Assert.That(Do(Failed()), Is.EqualTo("GetTicket"));
            Assert.That((Do(Failed()), state.Phase, state.FailedTries), Is.EqualTo(("", LivePhase.Waiting, 2)));
        }

        [Test]
        public void A_goodbye_says_how_long_to_wait()
        {
            Connect(seconds: 3000);
            Do(Goodbye("time_limit", spread: 30));
            Assert.That((state.Phase, Wait, state.FailedTries), Is.EqualTo((LivePhase.Waiting, 15.0, 0)));

            Do(TimeUp);
            Do(Given());
            Do(Goodbye("invalid_ticket"), random: 1);
            Assert.That((Wait, state.FailedTries, state.LastError), Is.EqualTo((10.0, 1, "invalid_ticket")));
        }

        [Test]
        public void A_stop_lasts_until_the_player_signs_in_again()
        {
            Connect();
            Assert.That(Do(Goodbye("game_closed", stop: true)), Is.Empty);
            now += 1_000_000;
            Assert.That((IsUp(DateTimeOffset.MaxValue), Do(Returned), state.Phase), Is.EqualTo((false, "", LivePhase.Stopped)));
            Assert.That(Do(new LiveEvent.SignedIn()), Is.EqualTo("GetTicket"));
        }

        [Test]
        public void A_stop_with_a_time_ends_then_by_toabas_clock()
        {
            var until = new DateTimeOffset(2027, 1, 8, 0, 0, 0, TimeSpan.Zero);
            Connect();
            Do(Goodbye("banned", stop: true, until: until));

            Assert.That((IsUp(), IsUp(until.AddSeconds(-1)), IsUp(until)), Is.EqualTo((false, false, true)));
            Assert.That(Do(TimeUp), Is.EqualTo("GetTicket"));
        }

        [Test]
        public void A_goodbye_about_the_session_has_toaba_checked_instead_of_believed()
        {
            foreach (var reason in new[] { "signed_out", "replaced", "account_deleted" })
            {
                state = new LiveState();
                Connect();
                Assert.That(Do(Goodbye(reason, stop: true)), Is.EqualTo("CheckSession"));
            }
        }

        [Test]
        public void Messages_are_read_and_unknown_ones_skipped()
        {
            foreach (var (text, expected) in new (string, LiveEvent)[]
            {
                ("{\"type\":\"welcome\",\"ping_seconds\":20,\"ping_timeout_seconds\":5,\"refresh\":true,\"spread_seconds\":10}", new LiveEvent.Welcome(20, 5, true, 10)),
                ("{\"type\":\"welcome\",\"ping_seconds\":\"soon\"}", new LiveEvent.Welcome(25, 8, true, 0)),
                ("{\"type\":\"welcome\",\"refresh\":false}", new LiveEvent.Welcome(25, 8, false, 0)),
                ("{\"type\":\"signal\",\"event\":\"toaba.mailbox.changed\",\"payload\":{},\"spread_seconds\":3}", new LiveEvent.Signal("toaba.mailbox.changed", 3)),
                ("{\"type\":\"goodbye\",\"reason\":\"restarting\",\"action\":\"reconnect\",\"spread_seconds\":30}", Goodbye("restarting", spread: 30)),
                ("{\"type\":\"goodbye\",\"reason\":\"new\",\"action\":\"dance\"}", Goodbye("new")),
                ("{\"type\":\"goodbye\",\"reason\":\"banned\",\"action\":\"stop\",\"until_time\":\"2027-01-08T00:00:00Z\"}",
                    Goodbye("banned", stop: true, until: new DateTimeOffset(2027, 1, 8, 0, 0, 0, TimeSpan.Zero))),
                ("{\"type\":\"ping\"}", Heard),
                ("{\"type\":\"signal\"}", Heard),
                ("{\"type\":5}", Heard),
                ("[1]", Heard),
                ("not json", Heard),
            })
                Assert.That(LiveMessage.Read(text), Is.EqualTo(expected), text);
            Assert.That((LiveMessage.IsPing("{\"type\": \"ping\"}"), LiveMessage.IsPing(LiveMessage.Pong), LiveMessage.IsPing("ping")),
                Is.EqualTo((true, false, false)));
        }
    }
}
