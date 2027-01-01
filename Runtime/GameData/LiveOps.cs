using System;
using System.Collections.Generic;

namespace Toaba
{
    /// <summary>
    /// The instances campaigns give the player. They change with the game data: see <see
    /// cref="GameData.HasUpdate"/>.
    /// </summary>
    public static class LiveOps
    {
        /// <summary>The live instances, by instance number.</summary>
        /// <exception cref="ToabaException"><c>game_data_not_loaded</c> before <see cref="GameData.LoadAsync"/> completes.</exception>
        /// <exception cref="InvalidOperationException">When <typeparamref name="T"/> isn't a registered type.</exception>
        public static IReadOnlyList<Live<T>> Live<T>() where T : GameDataDocument => Documents<T>().Live;

        /// <summary>
        /// Ended instances the player can still claim from, by instance number. <see cref="GameData.All{T}"/> leaves them
        /// out; the other reads find them.
        /// </summary>
        /// <exception cref="ToabaException"><c>game_data_not_loaded</c> before <see cref="GameData.LoadAsync"/> completes.</exception>
        /// <exception cref="InvalidOperationException"><typeparamref name="T"/> isn't a registered type.</exception>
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

        /// <summary>When the campaign ends, or the claim period of a claimable instance; null for no end.</summary>
        public DateTimeOffset? EndTime { get; }
    }
}
