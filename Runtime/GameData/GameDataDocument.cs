namespace Toaba
{
    /// <summary>An instance of a document template, read by generated game data code.</summary>
    public abstract class GameDataDocument
    {
        /// <summary>The instance's number, which never changes.</summary>
        public long Number { get; internal set; }
    }

    /// <summary>The one instance of a singleton template, read by generated game data code.</summary>
    public abstract class GameDataSingleton
    {
    }

    /// <summary>A component's values inside an instance, read by generated game data code.</summary>
    public abstract class GameDataComponent
    {
    }
}
