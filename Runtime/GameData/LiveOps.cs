using System;
using System.Collections.Generic;

namespace Toaba
{
    /// <summary>
    /// The instances only campaigns give the player. They change with the rest of the game data:
    /// see <see cref="GameData.HasUpdate"/>.
    /// </summary>
    public static class LiveOps
    {
        /// <summary>The instances campaigns made live, by instance number.</summary>
        /// <exception cref="ToabaException"><c>game_data_not_loaded</c> before <see cref="GameData.LoadAsync"/> completes.</exception>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<Live<T>> Live<T>() where T : GameDataDocument => Documents<T>().Live;

        /// <summary>
        /// The instances that ended and that the player can still claim from, by instance number.
        /// <see cref="GameData.All{T}"/> leaves them out, and the other reads find them.
        /// </summary>
        /// <exception cref="ToabaException"><c>game_data_not_loaded</c> before <see cref="GameData.LoadAsync"/> completes.</exception>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<Live<T>> Claimable<T>() where T : GameDataDocument => Documents<T>().Claimable;

        static GameDataDocumentTable<T> Documents<T>() where T : GameDataDocument => ToabaClient.Shared.GameData.Snapshot.Documents<T>();
    }

    /// <summary>An instance a campaign gives the player, and until when.</summary>
    public sealed class Live<T> where T : GameDataDocument
    {
        internal Live(T item, DateTimeOffset? endTime)
        {
            Item = item;
            EndTime = endTime;
        }

        public T Item { get; }

        /// <summary>
        /// When the campaign ends, null for one with no end; for an instance to claim, when its claim
        /// period ends. Count down with <see cref="Clock.Remaining"/>.
        /// </summary>
        public DateTimeOffset? EndTime { get; }
    }
}
