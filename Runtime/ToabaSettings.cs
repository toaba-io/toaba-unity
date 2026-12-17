using UnityEngine;

namespace Toaba
{
    // Edited in Project Settings → Toaba. It lives in a Resources folder so builds include it.
    internal sealed class ToabaSettings : ScriptableObject
    {
        public const string ResourceName = "ToabaSettings";

        [SerializeField] string appId;
        [SerializeField] string publishableKey;
        [SerializeField] string contentEnvironment;
        [SerializeField] string contentBucket;
        [SerializeField] string contentTag;
        [SerializeField] string gameDataChannel;
        [SerializeField] string gameDataBookmark;
        [SerializeField] string gameDataNamespace;
        [SerializeField] string functionsProject;

        public string AppId => appId;
        public string PublishableKey => publishableKey;

        /// <summary>The content set Addressables loads from, unless the game sets another.</summary>
        public string ContentEnvironment => contentEnvironment;

        public string ContentBucket => contentBucket;
        public string ContentTag => contentTag;

        /// <summary>The channel the game data code is generated from, when no bookmark is set; main when empty.</summary>
        public string GameDataChannel => gameDataChannel;

        /// <summary>The bookmark the game data code is generated from, in place of a channel.</summary>
        public string GameDataBookmark => gameDataBookmark;

        /// <summary>The namespace of the generated game data code; GameDefinitions when empty.</summary>
        public string GameDataNamespace => gameDataNamespace;

        /// <summary>The functions' .csproj or its folder, relative to the Unity project, which the functions code is generated from.</summary>
        public string FunctionsProject => functionsProject;

        public static ToabaSettings Load() => Resources.Load<ToabaSettings>(ResourceName);
    }
}
