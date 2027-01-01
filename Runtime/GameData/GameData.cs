using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The game data of the player's channel, read as the classes generated from its templates, with the values and
    /// instances live campaigns give the player. Signed-out players, and players the studio didn't move, are in channel
    /// main. An update waits for <see cref="ApplyAsync"/>.
    /// Before <see cref="LoadAsync"/> completes, reads throw <c>game_data_not_loaded</c>, and <c>TryGet</c> and
    /// <c>TryFind</c> return false. Afterwards they can be called from any thread.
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
        /// The device has no game data and can't get it: <c>network_error</c>, <c>not_found</c> when the channel serves
        /// none, <c>update_required</c>, <c>hash_mismatch</c>, <c>disk_full</c> or <c>storage_error</c>.
        /// </exception>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether the game data is loaded.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>Whether an update is ready for <see cref="ApplyAsync"/>. The next launch uses it too.</summary>
        public static bool HasUpdate => Service.HasUpdate;

        /// <summary>Raised when an update is ready, or replaces the one waiting.</summary>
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

        /// <summary>A template's instances, by instance number.</summary>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<T> All<T>() where T : GameDataDocument => Service.Snapshot.Documents<T>().All;

        /// <summary>The instance with a number.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no such instance.</exception>
        public static T Get<T>(long number) where T : GameDataDocument => Service.Snapshot.Documents<T>().Get(number);

        /// <summary>The instance with a number, if there is one.</summary>
        public static bool TryGet<T>(long number, out T document) where T : GameDataDocument =>
            TryRead(documents => documents.Search(number), out document);

        /// <summary>A singleton template's instance.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no instance of it.</exception>
        public static T Get<T>() where T : GameDataSingleton => Service.Snapshot.Singleton<T>().Get();

        /// <summary>The instance whose key parameter is <paramref name="key"/>.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the deploy has no such instance.</exception>
        /// <exception cref="InvalidOperationException">When the template has no key parameter.</exception>
        public static T Find<T>(string key) where T : GameDataDocument => Service.Snapshot.Documents<T>().Find(key);

        /// <summary>The instance whose key parameter is <paramref name="key"/>, if there is one.</summary>
        public static bool TryFind<T>(string key, out T document) where T : GameDataDocument =>
            TryRead(documents => documents.Lookup(key), out document);

        static bool TryRead<T>(Func<GameDataDocumentTable<T>, T> read, out T document) where T : GameDataDocument
        {
            document = Service.Current is { } snapshot ? read(snapshot.Documents<T>()) : null;
            return document != null;
        }
    }
}
