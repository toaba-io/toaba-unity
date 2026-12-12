using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    static class ToabaSettingsProvider
    {
        static readonly GUIContent AppIdLabel = new GUIContent(
            "App ID", "On the app's Settings → General page in the Toaba dashboard.");
        static readonly GUIContent KeyLabel = new GUIContent(
            "Publishable key", "Under Publishable keys on the app's Overview page in the Toaba dashboard.");

        static readonly GUIContent EnvironmentLabel = new GUIContent("Environment", "Such as production.");
        static readonly GUIContent BucketLabel = new GUIContent("Bucket", "The bucket the Addressables build is uploaded to.");
        static readonly GUIContent TagLabel = new GUIContent("Tag", "Such as live-1.4, one for each client version. The latest tag moves with every release.");

        static readonly GUIContent BookmarkLabel = new GUIContent(
            "Generate code from bookmark",
            "The bookmark Tools → Toaba → Generate Game Data Code reads. The bookmark main serves when empty.");
        static readonly GUIContent NamespaceLabel = new GUIContent(
            "Namespace", "The C# namespace of the code Tools → Toaba → Generate Game Data Code writes. GameDefinitions when empty.");

        internal const string Page = "Project/Toaba";

        static SerializedObject settings;

        [SettingsProvider]
        static SettingsProvider Create() =>
            new SettingsProvider(Page, SettingsScope.Project)
            {
                guiHandler = _ => Draw(),
                keywords = new[] { "Toaba", "App ID", "Publishable key", "Content", "Addressables", "Game data", "Bookmark", "Namespace" },
            };

        [MenuItem("Tools/Toaba/Settings")]
        static void Open() => SettingsService.OpenProjectSettings(Page);

        static void Draw()
        {
            if (settings == null || settings.targetObject == null)
                settings = ToabaSettings.Load() is ToabaSettings found ? new SerializedObject(found) : null;

            if (settings == null)
            {
                EditorGUILayout.HelpBox("Toaba isn't set up in this project.", MessageType.Info);
                if (GUILayout.Button("Set up Toaba", GUILayout.Width(120)))
                    settings = new SerializedObject(CreateAsset());
                return;
            }

            settings.Update();
            EditorGUILayout.PropertyField(settings.FindProperty("appId"), AppIdLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("publishableKey"), KeyLabel);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Content for Addressables", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Where Addressables loads from, unless the game sets Toaba.ContentPath.", MessageType.None);
            EditorGUILayout.PropertyField(settings.FindProperty("contentEnvironment"), EnvironmentLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("contentBucket"), BucketLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("contentTag"), TagLabel);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Game data", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("gameDataBookmark"), BookmarkLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("gameDataNamespace"), NamespaceLabel);
            if (settings.ApplyModifiedProperties())
                AssetDatabase.SaveAssetIfDirty(settings.targetObject);
        }

        static ToabaSettings CreateAsset()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Resources"))
                AssetDatabase.CreateFolder("Assets", "Resources");
            var asset = ScriptableObject.CreateInstance<ToabaSettings>();
            AssetDatabase.CreateAsset(asset, $"Assets/Resources/{ToabaSettings.ResourceName}.asset");
            return asset;
        }
    }
}
