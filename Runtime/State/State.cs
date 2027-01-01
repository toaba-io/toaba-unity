using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The signed-in player's collectibles, counters and records, held in memory. Load them once after sign-in, and
    /// they stay up to date: function calls and purchases bring their changes, gifts show as they arrive, and a return
    /// to the foreground reads changes made elsewhere. When another player signs in, theirs are loaded.
    /// Before <see cref="LoadAsync"/> completes, reads throw <c>state_not_loaded</c> and <c>TryFind</c> returns false.
    /// Afterwards they can be called from any thread.
    /// </summary>
    public static class State
    {
        static StateService Service => ToabaClient.Shared.State;

        /// <inheritdoc cref="StateService.LoadAsync"/>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether the player's state is loaded.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>
        /// Raised when the state is loaded, changes or is cleared, and when a counter expires. Check
        /// <see cref="IsLoaded"/> before reading in a handler.
        /// </summary>
        public static event Action Changed
        {
            add => Service.Changed += value;
            remove => Service.Changed -= value;
        }

        /// <summary>How many of the collectible the player has, 0 when none.</summary>
        public static long Quantity(ICollectible collectible) => Service.Snapshot.Quantity(collectible.Number);

        /// <summary>How many of the offer the player has ever bought.</summary>
        public static long Bought(IOffer offer) => Service.Snapshot.Bought(offer);

        /// <summary>The player's counter; its value is 0 when never set or expired.</summary>
        public static Counter Counter(PlayerCounter counter) => Service.Snapshot.Counter(counter);

        /// <summary>The instances of <typeparamref name="T"/> the player has at least one of, by instance number.</summary>
        /// <exception cref="ToabaException"><c>game_data_not_loaded</c> before <see cref="GameData.LoadAsync"/> completes.</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<T> Owned<T>() where T : GameDataDocument, ICollectible => Service.Snapshot.Owned(GameData.All<T>());

        /// <summary>
        /// The player's records of a template, ordered by key. Generated keys sort in the order the records were added. The
        /// list stays the same instance until one of its records changes.
        /// </summary>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't registered player data.</exception>
        public static IReadOnlyList<T> All<T>() where T : PlayerRecord => Service.Snapshot.Records<T>().All;

        /// <summary>The player's record with a key. An unchanged record stays the same instance.</summary>
        /// <exception cref="ToabaException"><c>not_found</c>: the player has no such record.</exception>
        public static T Find<T>(string key) where T : PlayerRecord => Service.Snapshot.Records<T>().Find(key);

        /// <summary>The player's record with a key, if there is one.</summary>
        public static bool TryFind<T>(string key, out T record) where T : PlayerRecord
        {
            record = Service.IsLoaded ? Service.Snapshot.Records<T>().Lookup(key) : null;
            return record != null;
        }

        /// <summary>
        /// The player's record of a singleton template, or one with default values when none is stored. An unchanged
        /// record stays the same instance.
        /// </summary>
        public static T Get<T>() where T : PlayerSingleton => Service.Snapshot.Records<T>().Get();
    }
}
