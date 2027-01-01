namespace Toaba
{
    /// <summary>An instance a <see cref="Ref{T}"/> can point to.</summary>
    public interface IGameDataDocument
    {
        long Number { get; }
    }

    /// <summary>An instance of a template. Generated game data code derives from it.</summary>
    public abstract class GameDataDocument : IGameDataDocument
    {
        /// <summary>The instance's number, which never changes.</summary>
        public long Number { get; internal set; }
    }

    /// <summary>The instance of a singleton template. Generated game data code derives from it.</summary>
    public abstract class GameDataSingleton
    {
    }

    /// <summary>A component of an instance or a player's record. Generated code derives from it.</summary>
    public abstract record GameDataComponent;
}
