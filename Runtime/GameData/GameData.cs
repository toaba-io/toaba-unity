using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The game data the player's channel serves, kept on the device, read as the classes generated
    /// from its templates. A player is in channel main unless the studio moves them, and so is a
    /// signed-out player. The game reads one deploy at a time. At launch, <see cref="LoadAsync"/>
    /// loads the data on the device. With none, or when the player has moved to another channel
    /// since the last launch, it downloads that channel's deploy first, and a moved player keeps
    /// the data on the device when that download fails. A newer deploy, or the deploy of a channel
    /// a sign-in, sign-out or dashboard move takes the player to while the game runs, is downloaded
    /// in the background and used from the next launch, or from <see cref="ApplyAsync"/>. Until
    /// <see cref="LoadAsync"/> completes, the reads throw a <see cref="ToabaException"/> with the code
    /// <c>game_data_not_loaded</c>, and <c>TryGet</c> and <c>TryFind</c> return false. Once loaded,
    /// the reads can be called from any thread.
    /// </summary>
    public static class GameData
    {
        static GameDataService Service => ToabaClient.Shared.GameData;

        /// <summary>The name of the channel the game data comes from; null before the first load.</summary>
        public static string Channel => Service.Channel;

        /// <summary>The name of the bookmark the game data comes from; null before the first load.</summary>
        public static string Bookmark => Service.Bookmark;

        /// <inheritdoc cref="GameDataService.LoadAsync"/>
        /// <exception cref="ToabaException">
        /// When the device has no game data yet: <c>network_error</c>, <c>not_found</c> when the
        /// player's channel serves nothing yet, <c>update_required</c> when the deploy needs a newer
        /// build of the game, <c>hash_mismatch</c>, <c>disk_full</c> or <c>storage_error</c>.
        /// </exception>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether <see cref="LoadAsync"/> has completed, so the reads below can be used.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>Whether another deploy is downloaded and waits for <see cref="ApplyAsync"/> or the next launch.</summary>
        public static bool HasUpdate => Service.HasUpdate;

        /// <summary>Raised when another deploy is downloaded and waits for <see cref="ApplyAsync"/> or the next launch.</summary>
        public static event Action UpdateDownloaded
        {
            add => Service.UpdateDownloaded += value;
            remove => Service.UpdateDownloaded -= value;
        }

        /// <inheritdoc cref="GameDataService.ApplyAsync"/>
        public static Awaitable<bool> ApplyAsync(CancellationToken cancellation = default) => Service.ApplyAsync(cancellation);

        /// <inheritdoc cref="GameDataService.UpdateAsync"/>
        public static Awaitable<bool> UpdateAsync(CancellationToken cancellation = default) => Service.UpdateAsync(cancellation);

        /// <summary>The ID of the deploy in use.</summary>
        public static string ChangeId => Service.Snapshot.Change;

        /// <summary>The SHA-256 of the definitions the deploy in use was made from.</summary>
        public static string DefinitionsSha256 => Service.Snapshot.DefinitionsSha256;

        /// <summary>A document template's instances in the deploy in use, by instance number.</summary>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<T> All<T>() where T : GameDataDocument => Service.Snapshot.Documents<T>().All;

        /// <summary>The instance with a number in the deploy in use.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no such instance.</exception>
        public static T Get<T>(long number) where T : GameDataDocument => Service.Snapshot.Documents<T>().Get(number);

        /// <summary>The instance with a number in the deploy in use, if there is one.</summary>
        public static bool TryGet<T>(long number, out T document) where T : GameDataDocument =>
            TryRead(documents => documents.Search(number), out document);

        /// <summary>A singleton template's instance in the deploy in use.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no instance of it.</exception>
        public static T Get<T>() where T : GameDataSingleton => Service.Snapshot.Singleton<T>().Get();

        /// <summary>The instance whose key parameter holds <paramref name="key"/>, in the deploy in use.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no such instance.</exception>
        /// <exception cref="InvalidOperationException">When the template has no key parameter.</exception>
        public static T Find<T>(string key) where T : GameDataDocument => Service.Snapshot.Documents<T>().Find(key);

        /// <summary>The instance whose key parameter holds <paramref name="key"/>, in the deploy in use, if there is one.</summary>
        public static bool TryFind<T>(string key, out T document) where T : GameDataDocument =>
            TryRead(documents => documents.Lookup(key), out document);

        // False before the first load.
        static bool TryRead<T>(Func<GameDataDocumentTable<T>, T> read, out T document) where T : GameDataDocument
        {
            document = Service.Current is { } snapshot ? read(snapshot.Documents<T>()) : null;
            return document != null;
        }
    }
}
