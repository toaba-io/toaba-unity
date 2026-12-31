using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Toaba.Http;
using Toaba.Tests.GameDefinitions;
using UnityEngine;
using static Toaba.Tests.GameDataBackend;

namespace Toaba.Tests
{
    public class GiftsTests
    {
        GameDataBackend backend;
        ToabaClient client;
        double realtime;
        int changes;

        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend { Revision = 3 };
            backend.Collectibles.Add((1, 10, 3));
            backend.Deploy("change_1", (6, 0, new[] { Instance(1) }));
            realtime = 1000;
            changes = 0;
            client = backend.Launch(new MemoryStore(), api: new ApiClient("pk_test", backend.Server.Url, NeverEnds, () => realtime));
            State.Changed += () => changes++;
        }

        [TearDown]
        public void TearDown() => backend.Dispose();

        // The only wait here is the one for what's live at launch.
        static Awaitable NeverEnds(TimeSpan wait, CancellationToken cancellation) => new AwaitableCompletionSource().Awaitable;

        async Task LoadedAsync()
        {
            await client.Players.SignInAnonymouslyAsync();
            await GameData.LoadAsync();
            await State.LoadAsync();
            changes = 0;
        }

        // Moves time on, after which the game asks again what's live.
        async Task AsksAfterAsync(double seconds)
        {
            var asked = backend.LiveRequests().Length;
            Pass(seconds);
            await Expect.Until(() => backend.LiveRequests().Length > asked);
            await client.GameData.AskAsync();
        }

        // Moves time on, after which it doesn't.
        async Task QuietAfterAsync(double seconds)
        {
            var asked = backend.LiveRequests().Length;
            Pass(seconds);
            await client.GameData.CheckAsync();
            Assert.That(backend.LiveRequests(), Has.Length.EqualTo(asked));
        }

        void Pass(double seconds)
        {
            realtime += seconds;
            client.GameData.Poll();
        }

        void Arrives(string id, long quantity)
        {
            backend.Revision++;
            backend.Collectibles[0] = (1, quantity, backend.Revision);
            backend.PendingEvents = backend.PendingEvents.Where(pending => pending != id).ToArray();
        }

        static long Gems => State.Quantity(GameData.Get<Currency>(1));

        [Test]
        public async Task A_gift_shows_once_an_answer_no_longer_names_it()
        {
            backend.PendingEvents = new[] { "gift_1" };
            await LoadedAsync();

            await AsksAfterAsync(1);
            Assert.That((Gems, changes), Is.EqualTo((10L, 0)));

            Arrives("gift_1", 60);
            await AsksAfterAsync(1);
            await Expect.Until(() => changes == 1);
            Assert.That(Gems, Is.EqualTo(60));
            await QuietAfterAsync(3600);
        }

        [Test]
        public async Task The_game_asks_less_and_less_for_two_minutes_and_starts_over_for_a_new_gift()
        {
            backend.PendingEvents = new[] { "gift_1" };
            await LoadedAsync();
            foreach (var pause in new[] { 1, 1, 2, 4, 8, 16, 32, 64 })
            {
                await QuietAfterAsync(pause - 0.5);
                await AsksAfterAsync(0.5);
            }
            await QuietAfterAsync(3600);

            backend.PendingEvents = new[] { "gift_1", "gift_2" };
            await client.GameData.AskAsync();
            Arrives("gift_2", 60);
            await AsksAfterAsync(1);
            await Expect.Until(() => Gems == 60);
        }

        [Test]
        public async Task Signing_out_ends_the_wait()
        {
            backend.PendingEvents = new[] { "gift_1" };
            await LoadedAsync();
            var arrived = 0;
            client.GameData.GiftArrived += () => arrived++;

            await client.Players.SignOutAsync();

            await QuietAfterAsync(3600);
            Assert.That(arrived, Is.EqualTo(0));
        }

        [Test]
        public async Task A_gift_that_arrives_while_the_state_loads_shows_after_it()
        {
            backend.PendingEvents = new[] { "gift_1" };
            await client.Players.SignInAnonymouslyAsync();
            await GameData.LoadAsync();
            backend.ListDeferred = new TaskCompletionSource<bool>();
            var loading = client.State.LoadAsync();
            await Expect.Until(() => backend.StateRequests().Length == 4);

            Arrives("gift_1", 60);
            await AsksAfterAsync(1);
            backend.ListDeferred.SetResult(true);
            await loading;

            await Expect.Until(() => Gems == 60);
        }
    }
}
