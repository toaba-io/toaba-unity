using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    static class ToabaSettingsProvider
    {
        const string PickApp = "Open Tools → Toaba → Open Window, sign in, and pick your app.";
        static readonly GUIContent AppIdLabel = new GUIContent("App ID", PickApp);
        static readonly GUIContent KeyLabel = new GUIContent("Publishable key", PickApp);

        static readonly GUIContent EnvironmentLabel = new GUIContent("Environment", "Such as production.");
        static readonly GUIContent BucketLabel = new GUIContent("Bucket", "The bucket the Addressables build is uploaded to.");
        static readonly GUIContent TagLabel = new GUIContent("Tag", "Such as live-1.4, one for each client version. The latest tag moves with every release.");

        static readonly GUIContent NamespaceLabel = new GUIContent(
            "Namespace", "The C# namespace of the code Tools → Toaba → Generate Game Data Code writes. GameDefinitions when empty.");

        static readonly GUIContent FunctionsProjectLabel = new GUIContent(
            "Functions project",
            "The .csproj of your functions, or its folder, relative to this Unity project. Tools → Toaba → Generate Functions Code builds it.");
        static readonly GUIContent DotnetLabel = new GUIContent(
            "dotnet", "The dotnet Tools → Toaba → Generate Functions Code builds the functions with. When empty, the one the .NET SDK installs, or else the one on the PATH.");

        internal const string Page = "Project/Toaba";

        static SerializedObject settings;

        [SettingsProvider]
        static SettingsProvider Create() =>
            new SettingsProvider(Page, SettingsScope.Project)
            {
                guiHandler = _ => Draw(),
                keywords = new[] { "Toaba", "App ID", "Publishable key", "Content", "Addressables", "Game data", "Namespace", "Functions" },
            };

        [SettingsProvider]
        static SettingsProvider Preferences() =>
            new SettingsProvider("Preferences/Toaba", SettingsScope.User)
            {
                guiHandler = _ =>
                {
                    var set = EditorPrefs.GetString(FunctionsGenerator.DotnetKey, "");
                    var dotnet = EditorGUILayout.DelayedTextField(DotnetLabel, set).Trim();
                    if (dotnet != set)
                        EditorPrefs.SetString(FunctionsGenerator.DotnetKey, dotnet);
                },
                keywords = new[] { "Toaba", "dotnet", "Functions" },
            };

        [MenuItem("Tools/Toaba/Settings")]
        internal static void Open() => SettingsService.OpenProjectSettings(Page);

        static void Draw()
        {
            if (settings == null || settings.targetObject == null)
                settings = ToabaSettings.Load() is ToabaSettings found ? new SerializedObject(found) : null;

            if (settings == null)
            {
                settings = DrawSetUp() is { } created ? new SerializedObject(created) : null;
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
            EditorGUILayout.HelpBox(
                "The code is generated from what your game reads, or from a bookmark picked in Tools → Toaba → Open Window.", MessageType.None);
            EditorGUILayout.PropertyField(settings.FindProperty("gameDataNamespace"), NamespaceLabel);
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Functions", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(settings.FindProperty("functionsProject"), FunctionsProjectLabel);
            if (settings.ApplyModifiedProperties())
                AssetDatabase.SaveAssetIfDirty(settings.targetObject);
        }

        /// <summary>Says Toaba isn't set up in this project, with a button that sets it up. Answers the settings it creates.</summary>
        internal static ToabaSettings DrawSetUp()
        {
            EditorGUILayout.HelpBox("Toaba isn't set up in this project.", MessageType.Info);
            return GUILayout.Button("Set up Toaba", GUILayout.Width(120)) ? CreateAsset() : null;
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
