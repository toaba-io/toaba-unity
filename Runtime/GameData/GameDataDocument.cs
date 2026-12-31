namespace Toaba
{
    /// <summary>What a reference resolves to: an instance of a document, collectible or offer template.</summary>
    public interface IGameDataDocument
    {
        long Number { get; }
    }

    /// <summary>An instance of a document, collectible or offer template, read by generated game data code.</summary>
    public abstract class GameDataDocument : IGameDataDocument
    {
        /// <summary>The instance's number, which never changes.</summary>
        public long Number { get; internal set; }
    }

    /// <summary>The one instance of a singleton template, read by generated game data code.</summary>
    public abstract class GameDataSingleton
    {
    }

    /// <summary>A component's values inside an instance or a player's record, read by generated code.</summary>
    public abstract record GameDataComponent;
}
