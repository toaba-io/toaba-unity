namespace Toaba
{
    /// <summary>
    /// A reference to an instance. It resolves in the deploy it was read from, even after the game moves to another; one
    /// from a player's record resolves in the game data in use. <typeparamref name="T"/> can be an interface, such as
    /// <see cref="ICollectible"/>.
    /// </summary>
    public readonly struct Ref<T> where T : class, IGameDataDocument
    {
        readonly IGameDataDocuments[] tables; // of T, or of each type that implements it
        readonly GameDataDeploy unregistered; // the deploy, for the error when T has no tables

        Ref(long number, GameDataDeploy deploy)
        {
            Number = number;
            tables = deploy?.Documents(typeof(T));
            unregistered = tables == null ? deploy : null;
        }

        /// <summary>Reads a reference, for generated game data code.</summary>
        public static Ref<T> Of(GameDataValue value) => new Ref<T>(value.Reference() ?? 0, value.Deploy);

        /// <summary>The instance's number; 0 for an empty reference.</summary>
        public long Number { get; }

        /// <summary>The instance referred to.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the reference is empty or its instance is gone.</exception>
        public T Value
        {
            get
            {
                if (Number == 0)
                    throw new ToabaException(ErrorCodes.NotFound, $"The reference to {typeof(T).Name} is empty.");
                if (tables != null)
                    return Find(tables);
                var deploy = unregistered ?? ToabaClient.Shared.GameData.Snapshot.Deploy;
                return Find(deploy.Documents(typeof(T)) ?? throw deploy.NotRegistered(typeof(T)));
            }
        }

        T Find(IGameDataDocuments[] found)
        {
            if (found.Length == 1)
                return (T)found[0].Get(Number);
            foreach (var table in found)
                if (table.Search(Number) is { } document)
                    return (T)document;
            throw new ToabaException(ErrorCodes.NotFound, $"The game data has no {typeof(T).Name} numbered {Number}.");
        }
    }
}
