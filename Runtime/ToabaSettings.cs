using UnityEngine;

namespace Toaba
{
    // In a Resources folder, so builds include it.
    internal sealed class ToabaSettings : ScriptableObject
    {
        public const string ResourceName = "ToabaSettings";

        [SerializeField] string appId;
        [SerializeField] string publishableKey;
        [SerializeField] string gameDataBookmark;
        [SerializeField] string gameDataNamespace;
        [SerializeField] string functionsProject;
        [SerializeField] string functionsChannel;

        public string AppId => appId;
        public string PublishableKey => publishableKey;

        /// <summary>The bookmark to generate game data code from; empty for the one channel main serves.</summary>
        public string GameDataBookmark => gameDataBookmark;

        /// <summary>The namespace of the generated game data code; GameDefinitions when empty.</summary>
        public string GameDataNamespace => gameDataNamespace;

        /// <summary>The functions project's folder, relative to the Unity project.</summary>
        public string FunctionsProject => functionsProject;

        /// <summary>The channel the Toaba window deploys the functions to; main when empty.</summary>
        public string FunctionsChannel => string.IsNullOrWhiteSpace(functionsChannel) ? PlayersService.MainChannel : functionsChannel.Trim();

        public static ToabaSettings Load() => Resources.Load<ToabaSettings>(ResourceName);
    }
}
