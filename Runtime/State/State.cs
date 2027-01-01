using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The signed-in player's collectibles, counters and records, as the app's functions left them, held in
    /// memory. Load them once after sign-in: a function call that changed them returns once the game
    /// holds the change, gifts from campaigns show as they arrive, and they catch up with changes
    /// made elsewhere when the app returns to the foreground. Signing out clears them, and the next
    /// player's are loaded in their place. Until <see cref="LoadAsync"/> completes, the reads throw a
    /// <see cref="ToabaException"/> with the code <c>state_not_loaded</c>, and <c>TryFind</c> returns
    /// false. Once loaded, the reads can be called from any thread.
    /// </summary>
    public static class State
    {
        static StateService Service => ToabaClient.Shared.State;

        /// <inheritdoc cref="StateService.LoadAsync"/>
        public static Awaitable LoadAsync(CancellationToken cancellation = default) => Service.LoadAsync(cancellation);

        /// <summary>Whether the player's state is loaded, so the reads below can be used.</summary>
        public static bool IsLoaded => Service.IsLoaded;

        /// <summary>
        /// Raised when the player's state is loaded, changes or is cleared, and when a counter
        /// lapses to 0 at its <see cref="Toaba.Counter.ExpireTime"/>. A handler checks
        /// <see cref="IsLoaded"/> before reading.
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

        /// <summary>The player's counter, 0 and without an update time when never set, and 0 once lapsed.</summary>
        public static Counter Counter(PlayerCounter counter) => Service.Snapshot.Counter(counter);

        /// <summary>The instances of <typeparamref name="T"/> in the game data in use that the player has at least one of, by instance number.</summary>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<T> Owned<T>() where T : GameDataDocument, ICollectible => Service.Snapshot.Owned(GameData.All<T>());

        /// <summary>
        /// The player's records of a player data template, by key: in the order they were added, unless a
        /// function gave their keys. The list stays the same instance until a record of <typeparamref name="T"/> changes.
        /// </summary>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't registered player data.</exception>
        public static IReadOnlyList<T> All<T>() where T : PlayerRecord => Service.Snapshot.Records<T>().All;

        /// <summary>
        /// The player's record with a key, the one generated when a function added it unless the function gave it.
        /// An unchanged record stays the same instance.
        /// </summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the player has no such record.</exception>
        public static T Find<T>(string key) where T : PlayerRecord => Service.Snapshot.Records<T>().Find(key);

        /// <summary>The player's record with a key, if there is one.</summary>
        public static bool TryFind<T>(string key, out T record) where T : PlayerRecord
        {
            record = Service.IsLoaded ? Service.Snapshot.Records<T>().Lookup(key) : null;
            return record != null;
        }

        /// <summary>
        /// The player's one record of a template, with each value at its default when the player has none yet.
        /// An unchanged record stays the same instance.
        /// </summary>
        public static T Get<T>() where T : PlayerSingleton => Service.Snapshot.Records<T>().Get();
    }
}
