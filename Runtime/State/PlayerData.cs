using System;

namespace Toaba
{
    /// <summary>A player's record, written by the app's functions.</summary>
    public abstract class PlayerData
    {
        private protected PlayerData()
        {
        }

        /// <summary>When the record was first stored; null for a singleton never stored.</summary>
        public DateTimeOffset? CreateTime { get; internal set; }

        /// <summary>When the record was last stored; null for a singleton never stored.</summary>
        public DateTimeOffset? UpdateTime { get; internal set; }
    }

    /// <summary>One of a player's records of a template. Generated code derives from it.</summary>
    public abstract class PlayerRecord : PlayerData
    {
        /// <summary>The record's key, unique among the player's records of its template.</summary>
        public string Key { get; internal set; }
    }

    /// <summary>A player's only record of a template. Generated code derives from it.</summary>
    public abstract class PlayerSingleton : PlayerData
    {
    }
}
