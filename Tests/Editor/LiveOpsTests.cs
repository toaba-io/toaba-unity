using System;
using System.IO;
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
    public class LiveOpsTests
    {
        const string Key = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
        const string End = "2027-10-18T00:00:00.000000Z";
        static readonly DateTimeOffset EndTime = new DateTimeOffset(2027, 10, 18, 0, 0, 0, TimeSpan.Zero);

        // Instance 5, a hero, encrypted beforehand.
        const string GhostKey = "D65c187Lwxj31QrPhAMc4B8SCSjr93do9iMhPUiXeJw=";
        const string Ghost =
            "ndAwmWwab1mDzpPNy0Q1kgrfdkgMhG3h2XmUH7SN0zGKZXOMyE6W8EU+O9DXTkrf+RXQdZUeS1BlDfgxpHeoSX7JYVQOpT1dZrHBysmM55YV7jbrwNm1QomUVSAEpCXKe1fPCZTDPWZZSOrl0e9buQuj7vcRglDHq47unusqn3taivwswmU=";

        GameDataBackend backend;
        MemoryStore store;
        ToabaClient client;
        Func<int> updates;

        // Heroes 1, 3 and 7 are always there; 2, 5 and 9 are only in campaigns, and so is shard 41, the only one.
        [SetUp]
        public void SetUp()
        {
            backend = new GameDataBackend();
            store = new MemoryStore();
            backend.SealedParts = new[]
            {
                new[] { (2L, Seal(Key, 2, Hero(2, "mage", ("w8e2r5ty", 9)))), (5L, Ghost) },
                new[] { (9L, Seal(Key, 2, Hero(9, "witch"))), (41L, Seal(Key, 7, Instance(41))), (60L, Seal(Key, 99, Instance(60))) },
            };
            Deploy("change_1");
            Launch();
        }

        [TearDown]
        public void TearDown() => backend.Dispose();

        void Deploy(string change) =>
            backend.Deploy(change, (2, 0, new[] { Hero(1, "knight"), Hero(3, "rogue", ("w8e2r5ty", 5)), Hero(7, "monk") }));

        void Launch()
        {
            client = backend.Launch(store, api: new ApiClient("pk_test", backend.Server.Url, Wait));
            updates = GameDataEvents.Downloads(client.GameData);
        }

        // Returns at once, except the wait for what's live at launch, which never ends.
        static Awaitable Wait(TimeSpan wait, CancellationToken cancellation)
        {
            var done = new AwaitableCompletionSource();
            if (wait != TimeSpan.FromSeconds(3))
                done.SetResult();
            return done.Awaitable;
        }

        async Task LoadedAsync()
        {
            await client.Players.SignInAnonymouslyAsync();
            await GameData.LoadAsync();
        }

        static long[] Heroes() => GameData.All<Hero>().Select(hero => hero.Number).ToArray();

        [Test]
        public async Task A_live_instance_is_in_every_read()
        {
            backend.LiveInstances = new[] { (2L, Key, End), (5, GhostKey, null), (9, Key, End), (41, Key, End), (60, Key, End), (999, Key, End) };
            backend.Live["pl_1"] = ("v1", null, new[] { (9L, "q2w3e4r5", (object)99) });

            await LoadedAsync();

            Assert.That(Heroes(), Is.EqualTo(new[] { 1, 2, 3, 5, 7, 9 }));
            var ghost = GameData.Find<Hero>("ghost");
            Assert.That((ghost.Number, ghost.Attack, ghost.Stats.Hp, ghost.Rival.Number), Is.EqualTo((5L, 7, 30, 2L)));
            Assert.That(GameData.Get<Hero>(5), Is.SameAs(ghost));
            Assert.That(GameData.Get<Hero>(3).Rival.Value, Is.SameAs(ghost));
            Assert.That(GameData.Get<Hero>(2).Rival.Value.Attack, Is.EqualTo(99));
            Assert.That(LiveOps.Live<Hero>().Select(live => (live.Item.Number, live.EndTime)),
                Is.EqualTo(new (long, DateTimeOffset?)[] { (2, EndTime), (5, null), (9, EndTime) }));
            Assert.That(LiveOps.Live<Hero>()[1].Item, Is.SameAs(ghost));
            Assert.That((GameData.All<Shard>().Single().Number, LiveOps.Live<Shard>().Count), Is.EqualTo((41L, 1)));
            Assert.That((LiveOps.Live<Currency>().Count, LiveOps.Claimable<Hero>().Count), Is.EqualTo((0, 0)));
        }

        [Test]
        public async Task An_instance_to_claim_is_found_but_not_listed()
        {
            backend.LiveInstances = new[] { (9L, Key, (string)null) };
            backend.ClaimableInstances = new[] { (5L, GhostKey, End) };

            await LoadedAsync();

            Assert.That(Heroes(), Is.EqualTo(new[] { 1, 3, 7, 9 }));
            Assert.That(LiveOps.Live<Hero>().Single().Item.Number, Is.EqualTo(9));
            var ended = LiveOps.Claimable<Hero>().Single();
            Assert.That((ended.Item.Key, ended.EndTime), Is.EqualTo(("ghost", (DateTimeOffset?)EndTime)));
            Assert.That(GameData.Find<Hero>("ghost"), Is.SameAs(ended.Item));
            Assert.That(GameData.Get<Hero>(3).Rival.Value, Is.SameAs(ended.Item));
        }

        [Test]
        public async Task Instances_come_and_go_as_updates()
        {
            await LoadedAsync();
            Assert.That((GameData.TryGet<Hero>(5, out _), GameData.TryFind<Hero>("ghost", out _), LiveOps.Live<Hero>().Count),
                Is.EqualTo((false, false, 0)));

            backend.LiveInstances = new[] { (5L, GhostKey, End) };
            await client.GameData.AskAsync();
            Assert.That((updates(), GameData.TryGet<Hero>(5, out _)), Is.EqualTo((1, false)));
            await GameData.ApplyAsync();
            Assert.That(LiveOps.Live<Hero>().Single().EndTime, Is.EqualTo(EndTime));

            backend.LiveInstances = new[] { (5L, GhostKey, (string)null) };
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That(LiveOps.Live<Hero>().Single().EndTime, Is.Null);

            (backend.LiveInstances, backend.ClaimableInstances) = (backend.ClaimableInstances, backend.LiveInstances);
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That((Heroes().Length, LiveOps.Claimable<Hero>().Count), Is.EqualTo((3, 1)));

            backend.ClaimableInstances = Array.Empty<(long, string, string)>();
            Assert.That(await GameData.UpdateAsync(), Is.True);
            Assert.That(GameData.TryGet<Hero>(5, out _), Is.False);
        }

        [Test]
        public async Task A_damaged_sealed_file_is_downloaded_again()
        {
            await LoadedAsync();
            var damaged = client.GameData.Current.Record.Manifest.Sealed[0];
            File.WriteAllBytes(Path.Combine(backend.Folder, "files", damaged.Sha256), new byte[damaged.SizeBytes]);
            backend.LiveInstances = new[] { (5L, GhostKey, End) };
            backend.Server.ClearRequests();

            Launch();
            await GameData.LoadAsync();

            Assert.That(GameData.Find<Hero>("ghost").Number, Is.EqualTo(5));
            Assert.That(backend.ObjectRequests().Select(request => request.Path), Is.EqualTo(new[] { "/objects/" + damaged.Sha256 }));
        }
    }
}
