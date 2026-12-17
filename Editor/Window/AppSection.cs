using System;
using System.Linq;
using UnityEditor;

namespace Toaba.Editor
{
    internal sealed class AppSection
    {
        public const string About = "The Toaba app this game talks to. Its ID and publishable key are saved in the project settings, so the whole team uses the same app.";

        readonly Action repaint;
        readonly Remote<Choices<Listed>> apps;
        string keyNote;

        public AppSection(Action repaint)
        {
            this.repaint = repaint;
            apps = new Remote<Choices<Listed>>(
                async org => new Choices<Listed>(
                    await EditorLogin.Current.ListAsync<Listed>($"/v1/iam/orgs/{Uri.EscapeDataString(org)}/apps"), app => app.Name),
                repaint);
        }

        public bool Read => apps.Value != null;

        public bool Lists(string appId) => apps.Value?.Items.Any(app => app.Id == appId?.Trim()) == true;

        public void Draw(ToabaSettings settings, Login login)
        {
            apps.For(login.Org.Id);
            if (settings == null)
            {
                ToabaSettingsProvider.DrawSetUp();
                return;
            }

            var appId = settings.AppId?.Trim() ?? "";
            var index = apps.Value?.Items.FindIndex(app => app.Id == appId) ?? -1;
            WindowGui.Dropdown("App", apps.Value, index, Placeholder(), app => Pick(settings, app), apps.Reload);
            if (index >= 0)
            {
                WindowGui.Value("App ID", appId);
                WindowGui.Value("Publishable key", settings.PublishableKey);
            }

            if (apps.Error != null)
                EditorGUILayout.HelpBox($"Couldn't read the apps of {login.Org.Name}. {apps.Error}", MessageType.Error);
            if (keyNote != null)
                EditorGUILayout.HelpBox(keyNote, MessageType.Warning);
            if (apps.Value?.Items.Count == 0)
                EditorGUILayout.HelpBox($"{login.Org.Name} has no apps yet. Create one in the dashboard.", MessageType.Info);
            else if (apps.Value != null && index < 0 && appId.Length > 0)
                EditorGUILayout.HelpBox(
                    $"This project's app ID, {appId}, isn't one of the apps of {login.Org.Name}. Pick one of them, or sign out and sign in to the org that has it.",
                    MessageType.Warning);
        }

        string Placeholder() => apps.Value != null ? "Pick an app…" : apps.Waiting("the apps");

        async void Pick(ToabaSettings settings, Listed app)
        {
            keyNote = null;
            ToabaWindow.SetSetting(settings, "appId", app.Id);
            repaint();
            try
            {
                var keys = await EditorLogin.Current.ListAsync<PublishableKey>($"/v1/iam/apps/{Uri.EscapeDataString(app.Id)}/publishable_keys");
                ToabaWindow.SetSetting(settings, "publishableKey", keys.LastOrDefault()?.Key ?? "");
                if (keys.Count == 0)
                    keyNote = $"{app.Name} has no publishable key yet. Create one in the dashboard.";
            }
            catch (Exception error)
            {
                keyNote = $"Couldn't read the publishable key of {app.Name}. {error.Message}";
            }
            repaint();
        }

        sealed class PublishableKey
        {
            public string Key { get; set; }
        }
    }
}
