using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>Toaba's content API for app_1's production/main bucket: each tag's release.</summary>
    internal sealed class ContentBackend : ObjectBackend
    {
        public const string Tags = "/v1/content/apps/app_1/environments/production/buckets/main/tags/";

        readonly Dictionary<string, (string ETag, (string Path, byte[] Bytes)[] Files)> releases =
            new Dictionary<string, (string, (string, byte[])[])>();

        /// <summary>Paths the files route no longer finds.</summary>
        public HashSet<string> Lost { get; } = new HashSet<string>();

        /// <summary>Files served as they are from other paths, as another host would.</summary>
        public Dictionary<string, byte[]> Elsewhere { get; } = new Dictionary<string, byte[]>();

        /// <summary>Runs once, after the next manifest is answered.</summary>
        public Action AfterManifest;

        /// <summary>
        /// When set, the bucket is private: its routes need this token, and the stored objects refuse
        /// a request that carries one, as object storage does with a signed URL.
        /// </summary>
        public string Token;

        public string ETag(string tag) => releases[tag].ETag;

        public void Release(string tag, params (string Path, string Content)[] files) =>
            Release(tag, files.Select(file => (file.Path, Encoding.UTF8.GetBytes(file.Content))).ToArray());

        public void Release(string tag, params (string Path, byte[] Bytes)[] files)
        {
            foreach (var file in files)
                Store(file.Bytes);
            releases[tag] = ($"\"{Guid.NewGuid():N}\"", files);
        }

        /// <summary>The requests for the stored object with this content.</summary>
        public TestServer.Request[] ContentRequests(string content) => ObjectRequests(Sha256(content));

        protected override bool Refuses(TestServer.Request request) =>
            Token != null && request.Headers.ContainsKey("Authorization");

        protected override TestServer.Response Respond(TestServer.Request request, string path)
        {
            if (Elsewhere.TryGetValue(path, out var file))
                return new TestServer.Response { Status = 200, Body = file };
            var authorization = request.Headers.TryGetValue("Authorization", out var sent) ? sent : null;
            if (Token != null && authorization != "Bearer " + Token)
                return TestServer.Response.Text(401, "{\"error\":\"unauthenticated\"}");

            var parts = path.Substring(Tags.Length).Split(new[] { '/' }, 3);
            if (!releases.TryGetValue(parts[0], out var release))
                return NotFound();
            if (parts[1] == "manifest")
            {
                var etag = new[] { ("ETag", release.ETag) };
                if (request.Headers.TryGetValue("If-None-Match", out var held) && held == release.ETag)
                    return new TestServer.Response { Status = 304, Headers = etag };
                var manifest = Json.Serialize(new
                {
                    Data = new
                    {
                        Format = 1,
                        Entries = release.Files.OrderBy(entry => entry.Path, StringComparer.Ordinal).Select(entry => new
                        {
                            entry.Path,
                            Sha256 = Sha256(entry.Bytes),
                            SizeBytes = entry.Bytes.Length,
                            ContentType = "application/octet-stream",
                        }),
                    },
                });
                AfterManifest?.Invoke();
                AfterManifest = null;
                return TestServer.Response.Text(200, manifest, etag);
            }

            var found = release.Files.Where(entry => entry.Path == parts[2] && !Lost.Contains(entry.Path)).ToArray();
            return found.Length == 0 ? NotFound() : Redirect(Sha256(found[0].Bytes));
        }
    }
}
