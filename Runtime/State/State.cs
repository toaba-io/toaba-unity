using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// The signed-in player's items and counters, as the app's functions left them, held in memory.
    /// Load them once after sign-in: a function call that changed them returns once the game holds
    /// the change, and they catch up with changes made elsewhere when the app returns to the
    /// foreground. Signing out clears them, and the next player's are loaded in their place. Until
    /// <see cref="LoadAsync"/> completes, the reads throw a <see cref="ToabaException"/> with the
    /// code <c>state_not_loaded</c>. Once loaded, the reads can be called from any thread.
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

        /// <summary>How many of the item the player has, 0 when none.</summary>
        public static long Quantity(IOwnable item) => Service.Snapshot.Quantity(item);

        /// <summary>The player's counter, 0 and without an update time when never set, and 0 once lapsed.</summary>
        public static Counter Counter(PlayerCounter counter) => Service.Snapshot.Counter(counter);

        /// <summary>The instances of <typeparamref name="T"/> in the game data in use that the player has at least one of, by instance number.</summary>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<T> Owned<T>() where T : GameDataDocument, IOwnable => Service.Snapshot.Owned(GameData.All<T>());
    }
}
