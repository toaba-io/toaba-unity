using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// Generating the game data code: from what the game reads, the bookmark main serves, or from
    /// another bookmark to try game data out before players get it.
    /// </summary>
    internal sealed class GameDataSection
    {
        public const string About = "Turns your templates into C# classes, so your game and your functions read game data with types, e.g. Banner.Cost. Generate again after you change a template.";

        readonly Action repaint;
        readonly Remote<Sources> sources;
        readonly ResultLine result = new ResultLine("Toaba.GameData.Result");
        bool? open;

        public GameDataSection(Action repaint)
        {
            this.repaint = repaint;
            sources = new Remote<Sources>(ReadAsync, repaint);
        }

        static async Task<Sources> ReadAsync(string appId)
        {
            var bookmarks = EditorLogin.Current.ListAsync<BookmarkAnswer>($"/v1/game_data/apps/{Uri.EscapeDataString(appId)}/bookmarks");
            var served = GameDataGenerator.ServedAsync(EditorLogin.Current, appId);
            return new Sources(await served, await bookmarks);
        }

        public void Draw(ToabaSettings settings, bool appListed)
        {
            sources.For(appListed ? settings.AppId.Trim() : null);
            if (!appListed)
            {
                WindowGui.Muted("Pick an app above to generate the code of its game data.");
                return;
            }

            var bookmark = settings.GameDataBookmark?.Trim() is { Length: > 0 } set ? set : null;
            var (line, ready) = Summary(bookmark);
            WindowGui.Line(line, sources.Reload);

            GUILayout.Space(8);
            WindowGui.Row(() =>
            {
                using (new EditorGUI.DisabledScope(!EditorJob.Idle || !ready))
                    if (WindowGui.Primary("Generate code"))
                        Generate(GameDataGenerator.FromSettings(EditorLogin.Current, settings));
            });
            WindowGui.Result(result);

            GUILayout.Space(4);
            var unfolded = open ?? bookmark != null;
            if (EditorGUILayout.Foldout(unfolded, "Generate from another bookmark", true) != unfolded)
                open = !unfolded;
            if (unfolded)
                WindowGui.Indented(() =>
                {
                    WindowGui.Muted("Use the templates of another bookmark, to try changes before players get them.");
                    WindowGui.Dropdown(
                        "Generate from", sources.Value?.Choices, sources.Value?.Choices.Items.IndexOf(bookmark ?? "") ?? -1,
                        sources.Value != null ? "Pick a bookmark…" : sources.Waiting("the bookmarks"), picked => Pick(settings, picked));
                });
        }

        (string Line, bool Ready) Summary(string bookmark) => (bookmark, sources.Value) switch
        {
            _ when sources.Error != null => ($"Couldn't read what your game reads. {sources.Error}", true),
            (_, null) => (sources.Waiting("what your game reads"), true),
            (null, { Served: null }) => (GameDataGenerator.NothingServed, false),
            (null, var read) => ($"Your game reads <b>{read.Served}</b> (served on channel {PlayersService.MainChannel}){Deployed(read.Find(read.Served))}.", true),
            (_, var read) when read.Find(bookmark) == null => ($"The app has no bookmark {bookmark}.", false),
            (_, var read) when read.Find(bookmark).Change == null => ($"Bookmark {bookmark} has no deploy yet.", false),
            (_, var read) when read.Served == bookmark => ($"Generating from bookmark <b>{bookmark}</b>, which your game reads{Deployed(read.Find(bookmark))}.", true),
            (_, var read) => ($"Generating from bookmark <b>{bookmark}</b>. Your game reads {(read.Served == null ? "nothing yet" : $"<b>{read.Served}</b>")}.", true),
        };

        static string Deployed(BookmarkAnswer bookmark) =>
            bookmark?.Change?.DeployTime is { } deployed ? $" · deployed {WindowGui.Ago(DateTimeOffset.UtcNow - deployed)}" : "";

        void Pick(ToabaSettings settings, string bookmark)
        {
            ToabaWindow.SetSetting(settings, "gameDataBookmark", bookmark);
            repaint();
        }

        async void Generate(GameDataGenerator generator)
        {
            result.Set(false, null);
            var (failed, line) = await EditorJob.RunAsync(GameDataGenerator.Title, generator.Source, generator.GenerateIntoProjectAsync, generator.Explain);
            result.Set(failed, line);
            repaint();
            FunctionsWatch.Check();
        }

        sealed class Sources
        {
            public readonly string Served;
            public readonly Choices<string> Choices;
            readonly IReadOnlyList<BookmarkAnswer> bookmarks;

            public Sources(string served, IReadOnlyList<BookmarkAnswer> bookmarks)
            {
                Served = served;
                this.bookmarks = bookmarks;
                Choices = new Choices<string>(bookmarks.Select(item => item.Id).Prepend(""), id => id == "" ? "What your game reads" : id);
            }

            public BookmarkAnswer Find(string id) => bookmarks.FirstOrDefault(item => item.Id == id);
        }

        sealed class BookmarkAnswer
        {
            public string Id { get; set; }
            public BookmarkChange Change { get; set; }
        }

        sealed class BookmarkChange
        {
            public DateTimeOffset? DeployTime { get; set; }
        }
    }
}
