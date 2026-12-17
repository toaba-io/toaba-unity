using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Toaba.Editor
{
    /// <summary>
    /// The app this project uses, picked from the org's apps. The project settings keep it, with the
    /// app's newest publishable key, for the whole team.
    /// </summary>
    internal sealed class AppSection
    {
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

        public bool Lists(string appId) => apps.Value?.Items.Any(app => app.Id == appId?.Trim()) == true;

        public void Draw(ToabaSettings settings)
        {
            var login = EditorLogin.Current.Login;
            apps.For(login?.Org.Id);
            if (login == null)
            {
                EditorGUILayout.LabelField("Sign in to pick the app this project uses.", EditorStyles.wordWrappedLabel);
                return;
            }
            if (settings == null)
            {
                ToabaSettingsProvider.DrawSetUp();
                return;
            }
            if (apps.Error != null)
            {
                EditorGUILayout.HelpBox($"Couldn't read the apps of {login.Org.Name}. {apps.Error}", MessageType.Error);
                if (GUILayout.Button("Try again", GUILayout.Width(120)))
                    apps.Reload();
                return;
            }
            if (apps.Value == null)
            {
                EditorGUILayout.LabelField($"Reading the apps of {login.Org.Name}…");
                return;
            }

            var appId = settings.AppId?.Trim() ?? "";
            var index = apps.Value.Items.FindIndex(app => app.Id == appId);
            using (new EditorGUILayout.HorizontalScope())
            {
                var chosen = EditorGUILayout.Popup("App", index, apps.Value.Labels);
                if (chosen != index)
                    Pick(settings, apps.Value.Items[chosen]);
                if (GUILayout.Button("Refresh", EditorStyles.miniButton, GUILayout.Width(60)))
                    apps.Reload();
            }

            if (keyNote != null)
                EditorGUILayout.HelpBox(keyNote, MessageType.Warning);
            if (apps.Value.Items.Count == 0)
                EditorGUILayout.HelpBox($"{login.Org.Name} has no apps yet. Create one in the dashboard.", MessageType.Info);
            else if (index < 0 && appId.Length > 0)
                EditorGUILayout.HelpBox(
                    $"This project's app ID, {appId}, isn't one of the apps of {login.Org.Name}. Pick one of them, or sign out and sign in to the org that has it.",
                    MessageType.Warning);
            else if (index < 0)
                EditorGUILayout.HelpBox("Pick the app this project uses. The project settings keep it for the whole team.", MessageType.Info);
        }

        async void Pick(ToabaSettings settings, Listed app)
        {
            keyNote = null;
            ToabaWindow.SetSettings(settings, ("appId", app.Id));
            try
            {
                var keys = await EditorLogin.Current.ListAsync<PublishableKey>($"/v1/iam/apps/{Uri.EscapeDataString(app.Id)}/publishable_keys");
                ToabaWindow.SetSettings(settings, ("publishableKey", keys.LastOrDefault()?.Key ?? ""));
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
