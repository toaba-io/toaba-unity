using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Toaba.Editor
{
    internal static class GeneratedCode
    {
        internal const string Extension = ".g.cs";
        static readonly Encoding Utf8 = new UTF8Encoding(false);

        /// <summary>
        /// Writes the files that changed, then deletes the generated files not given, with their
        /// .meta and the folders that leaves empty. Returns whether anything changed.
        /// </summary>
        /// <param name="files">Paths relative to the folder, with "/" between names.</param>
        public static bool Write(string folder, IEnumerable<(string Path, string Content)> files)
        {
            var root = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            var targets = files
                .GroupBy(file => root + file.Path.Replace('/', Path.DirectorySeparatorChar))
                .ToDictionary(group => group.Key, group => Utf8.GetBytes(group.Last().Content));
            var written = targets.Where(target => !Unchanged(target.Key, target.Value)).ToList();
            var removed = (Directory.Exists(root)
                    ? Directory.EnumerateFiles(root, "*" + Extension, SearchOption.AllDirectories)
                    : Enumerable.Empty<string>())
                .Where(file => file.EndsWith(Extension, StringComparison.Ordinal) && !targets.ContainsKey(file))
                .ToList();

            foreach (var (target, bytes) in written)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.WriteAllBytes(target, bytes);
            }
            foreach (var file in removed)
            {
                File.Delete(file);
                File.Delete(file + ".meta");
            }
            foreach (var directory in removed.SelectMany(file => Folders(root, file)).Distinct().OrderByDescending(d => d.Length))
                Prune(directory);
            return written.Count + removed.Count > 0;
        }

        // An unchanged file keeps its time, so Unity doesn't import it again.
        static bool Unchanged(string file, byte[] bytes) =>
            File.Exists(file)
            && new FileInfo(file).Length == bytes.Length
            && File.ReadAllBytes(file).AsSpan().SequenceEqual(bytes);

        static IEnumerable<string> Folders(string root, string file)
        {
            var names = file.Substring(root.Length).Split(Path.DirectorySeparatorChar);
            return Enumerable.Range(1, names.Length - 1)
                .Select(count => root + string.Join(Path.DirectorySeparatorChar.ToString(), names.Take(count)));
        }

        static void Prune(string directory)
        {
            if (!Directory.Exists(directory) || Directory.EnumerateFileSystemEntries(directory).Any())
                return;
            Directory.Delete(directory);
            File.Delete(directory + ".meta");
        }
    }
}
