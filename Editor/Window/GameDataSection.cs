using System;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>The channel or bookmark the game data code is generated from, and generating it.</summary>
    internal sealed class GameDataSection
    {
        readonly Action repaint;
        readonly Remote<Choices<(string Channel, string Bookmark)>> sources;
        (bool Failed, string Line)? result;

        public GameDataSection(Action repaint)
        {
            this.repaint = repaint;
            sources = new Remote<Choices<(string Channel, string Bookmark)>>(ReadSourcesAsync, repaint);
        }

        static async Task<Choices<(string Channel, string Bookmark)>> ReadSourcesAsync(string appId)
        {
            var path = $"/v1/game_data/apps/{Uri.EscapeDataString(appId)}";
            var lists = await Task.WhenAll(
                EditorLogin.Current.ListAsync<Listed>(path + "/channels"), EditorLogin.Current.ListAsync<Listed>(path + "/bookmarks"));
            return new Choices<(string Channel, string Bookmark)>(
                lists[0].Select(channel => (Channel: channel.Id, Bookmark: (string)null))
                    .Concat(lists[1].Select(bookmark => (Channel: (string)null, Bookmark: bookmark.Id))),
                source => GameDataGenerator.Label(source.Channel, source.Bookmark));
        }

        public void Draw(ToabaSettings settings, bool appListed)
        {
            var canGenerate = appListed && GameDataGenerator.CanGenerate(settings);
            sources.For(canGenerate ? settings.AppId.Trim() : null);
            if (!canGenerate)
            {
                EditorGUILayout.LabelField("Pick an app to generate the code of its game data.", EditorStyles.wordWrappedLabel);
                return;
            }

            var generator = GameDataGenerator.FromSettings(EditorLogin.Current, settings);
            DrawSources(settings, generator);
            using (new EditorGUI.DisabledScope(!GeneratorMenu.Idle))
                if (GUILayout.Button("Generate code", GUILayout.Width(120)))
                    Generate(generator);
            if (result is { } shown)
                EditorGUILayout.HelpBox(shown.Line, shown.Failed ? MessageType.Error : MessageType.Info);
        }

        void DrawSources(ToabaSettings settings, GameDataGenerator generator)
        {
            if (sources.Error != null)
            {
                EditorGUILayout.HelpBox($"Couldn't read the app's channels and bookmarks. {sources.Error}", MessageType.Error);
                if (GUILayout.Button("Try again", GUILayout.Width(120)))
                    sources.Reload();
                return;
            }
            if (sources.Value == null)
            {
                EditorGUILayout.LabelField("Reading the app's channels and bookmarks…");
                return;
            }

            var index = sources.Value.Items.IndexOf((generator.Bookmark == null ? generator.Channel : null, generator.Bookmark));
            using (new EditorGUILayout.HorizontalScope())
            {
                var chosen = EditorGUILayout.Popup("Generate from", index, sources.Value.Labels);
                if (chosen != index)
                    ToabaWindow.SetSettings(
                        settings,
                        ("gameDataChannel", sources.Value.Items[chosen].Channel ?? ""),
                        ("gameDataBookmark", sources.Value.Items[chosen].Bookmark ?? ""));
                if (GUILayout.Button("Refresh", EditorStyles.miniButton, GUILayout.Width(60)))
                    sources.Reload();
            }
            if (sources.Value.Items.Count == 0)
                EditorGUILayout.HelpBox("The app has no game data yet. Deploy game data in the dashboard.", MessageType.Info);
            else if (index < 0)
                EditorGUILayout.HelpBox($"{generator.Source} isn't among the app's channels and bookmarks. Pick one of them.", MessageType.Warning);
        }

        async void Generate(GameDataGenerator generator)
        {
            result = null;
            var outcome = await GeneratorMenu.RunAsync(
                GameDataGenerator.Title, generator.Source, generator.GenerateIntoProjectAsync, generator.Explain);
            result = outcome.Line == null ? null : outcome;
            repaint();
        }
    }
}
