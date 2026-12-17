using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEditor;

namespace Toaba.Editor
{
    /// <summary>Writes the code the game invokes its functions with, from a build's description of them.</summary>
    internal static class FunctionsGenerator
    {
        internal const string Folder = "Assets/Toaba/Generated/Functions";
        internal const string Generated = Folder + "/Functions" + GeneratedCode.Extension;
        internal const string Title = "Update Function Invocations";

        /// <summary>Writes the code into <see cref="Folder"/>. Answers whether it changed, and what it wrote.</summary>
        public static (bool Changed, string Line) Write(JObject description, string project)
        {
            var code = FunctionsCode.Write(description, Path.GetFileName(project.TrimEnd('/', '\\')));
            var changed = GeneratedCode.Write(Folder, new[] { (Path.GetFileName(Generated), code) });
            if (changed)
                AssetDatabase.Refresh();
            var raw = description["raw"].Values<string>().ToList();
            return (changed, $"Toaba wrote the invocations of {FunctionsProject.Count(description["functions"].Count())} in {Folder}."
                             + (raw.Count == 0 ? "" : $" Left out, as they answer HTTP themselves: {string.Join(", ", raw)}."));
        }

        /// <summary>The functions the project holds, those that answer HTTP themselves included.</summary>
        public static int Count(JObject description) => description["functions"].Count() + description["raw"].Count();
    }
}
