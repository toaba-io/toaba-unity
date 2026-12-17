using System;
using UnityEditor;
using UnityEditor.AddressableAssets.Build;

namespace Toaba.Editor
{
    /// <summary>Build → Build &amp; Release to Toaba in the Addressables Groups window: a new build, released as the Content card does.</summary>
    sealed class ToabaBuildMenu : AddressablesBuildMenuNewBuild
    {
        string folder;

        public override string BuildMenuPath => "Build & Release to Toaba";

        public override bool SelectableBuildScript => false;

        public override int Order => -15;

        public override bool OnPrebuild(AddressablesDataBuilderInput input)
        {
            try
            {
                if (ContentSection.Blocker() is { } blocker)
                    throw new InvalidOperationException(blocker);
                folder = AddressablesContent.Clear(input.AddressableSettings);
                return true;
            }
            catch (InvalidOperationException error)
            {
                EditorUtility.DisplayDialog(ContentPublish.Title, error.Message, "OK");
                return false;
            }
        }

        public override bool OnPostbuild(AddressablesDataBuilderInput input, AddressablesPlayerBuildResult result)
        {
            if (string.IsNullOrEmpty(result.Error))
                EditorApplication.delayCall += () => ContentSection.Release("Releasing the Addressables content", () => folder);
            return true;
        }
    }
}
