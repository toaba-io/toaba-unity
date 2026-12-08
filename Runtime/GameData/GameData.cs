using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The game data deployed to the bookmark set in Project Settings → Toaba, kept on the device.
    /// The game reads one deploy at a time: a newer one is downloaded in the background and used
    /// from the next launch, or from <see cref="ApplyAsync"/>. The reads throw
    /// InvalidOperationException until <see cref="LoadAsync"/> completes.
    /// </summary>
    public static class GameData
    {
        static GameDataService Service => ToabaClient.Shared.GameData;

        /// <summary>The bookmark the game data comes from, such as production.</summary>
        public static string Bookmark => Service.Bookmark;

        /// <inheritdoc cref="GameDataService.LoadAsync"/>
        /// <exception cref="ToabaException">
        /// When the device has no game data yet: <c>network_error</c>, <c>not_found</c> when the
        /// bookmark serves nothing, <c>update_required</c> when the deploy needs a newer build of
        /// the game, <c>hash_mismatch</c>, <c>disk_full</c> or <c>storage_error</c>.
        /// </exception>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether <see cref="LoadAsync"/> has completed, so the reads below can be used.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>Whether a newer deploy is downloaded and waits for <see cref="ApplyAsync"/> or the next launch.</summary>
        public static bool HasUpdate => Service.HasUpdate;

        /// <summary>Raised when a newer deploy has been downloaded in full.</summary>
        public static event Action UpdateDownloaded
        {
            add => Service.UpdateDownloaded += value;
            remove => Service.UpdateDownloaded -= value;
        }

        /// <inheritdoc cref="GameDataService.ApplyAsync"/>
        public static Awaitable<bool> ApplyAsync(CancellationToken cancellation = default) => Service.ApplyAsync(cancellation);

        /// <summary>The ID of the deploy in use.</summary>
        public static string ChangeId => Service.Snapshot.Change;

        /// <summary>When the deploy in use was deployed.</summary>
        public static DateTimeOffset DeployTime => Service.Snapshot.DeployTime;

        /// <summary>The SHA-256 of the definitions the deploy in use was made from.</summary>
        public static string DefinitionsSha256 => Service.Snapshot.DefinitionsSha256;

        /// <summary>The numbers of the templates the deploy in use has instances of, in order.</summary>
        public static IReadOnlyList<long> Templates => Service.Snapshot.Templates;

        /// <summary>
        /// A template's instances in the deploy in use, by instance number. Empty for a template it
        /// has none of. The rows don't change when the game moves to another deploy.
        /// </summary>
        public static IReadOnlyList<GameDataRow> Rows(long template) => Service.Snapshot.Rows(template);
    }
}
