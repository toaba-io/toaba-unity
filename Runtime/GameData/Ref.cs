namespace Toaba
{
    /// <summary>
    /// A reference to a document, resolved in the deploy it was read from, even after the game
    /// moves to a newer one.
    /// </summary>
    public readonly struct Ref<T> where T : GameDataDocument
    {
        readonly GameDataDocumentTable<T> table;
        readonly GameDataDeploy unregistered; // the deploy, when no registered type is T

        Ref(long number, GameDataDeploy deploy)
        {
            Number = number;
            table = deploy?.Documents<T>();
            unregistered = table == null ? deploy : null;
        }

        /// <summary>
        /// The reference the value holds, in the deploy the value belongs to. Its number is 0 when
        /// the value is absent or holds another type.
        /// </summary>
        public static Ref<T> Of(GameDataValue value) => new Ref<T>(value.Reference() ?? 0, value.Deploy);

        /// <summary>The number of the instance referred to; 0 for none.</summary>
        public long Number { get; }

        /// <summary>The instance referred to.</summary>
        /// <exception cref="ToabaException"><c>not_found</c> when the number is 0 or the deploy has no such instance.</exception>
        public T Value
        {
            get
            {
                if (Number != 0 && table != null)
                    return table.Get(Number);
                if (Number != 0 && unregistered != null)
                    throw unregistered.NotRegistered(typeof(T));
                throw new ToabaException(ErrorCodes.NotFound, $"The reference to {typeof(T).Name} is empty.");
            }
        }
    }
}
