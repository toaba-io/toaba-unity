using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>Toaba's content API for app_1's production/main bucket: each tag's release and the stored objects.</summary>
    internal sealed class ContentBackend : IDisposable
    {
        public const string Tags = "/v1/content/apps/app_1/environments/production/buckets/main/tags/";

        readonly Dictionary<string, (string ETag, (string Path, byte[] Bytes)[] Files)> releases =
            new Dictionary<string, (string, (string, byte[])[])>();
        readonly Dictionary<string, byte[]> objects = new Dictionary<string, byte[]>();

        public TestServer Server { get; }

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

        /// <summary>How many of the next object requests answer 503.</summary>
        public int FailingObjects;

        /// <summary>A folder for a content store, deleted with the backend.</summary>
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));

        public ContentBackend() => Server = new TestServer { Respond = Respond };

        public void Dispose()
        {
            Server.Dispose();
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, true);
        }

        /// <summary>A client of this backend whose waits return at once and are recorded.</summary>
        public ApiClient Api(List<TimeSpan> waits = null) =>
            new ApiClient("pk_test", Server.Url, Instant.Wait(waits ?? new List<TimeSpan>()));

        public string ETag(string tag) => releases[tag].ETag;

        public void Release(string tag, params (string Path, string Content)[] files) =>
            Release(tag, files.Select(file => (file.Path, Encoding.UTF8.GetBytes(file.Content))).ToArray());

        public void Release(string tag, params (string Path, byte[] Bytes)[] files)
        {
            foreach (var file in files)
                objects[Sha256(file.Bytes)] = file.Bytes;
            releases[tag] = ($"\"{Guid.NewGuid():N}\"", files);
        }

        public TestServer.Request[] ObjectRequests(string content = null) => Server.Requests
            .Where(request => request.Path.StartsWith("/objects/" + (content == null ? "" : Sha256(content))))
            .ToArray();

        public static string Sha256(string content) => Sha256(Encoding.UTF8.GetBytes(content));

        public static string Sha256(byte[] bytes) => Crypto.Hex(Crypto.Sha256(bytes));

        TestServer.Response Respond(TestServer.Request request)
        {
            var path = Uri.UnescapeDataString(request.Target.Split('?')[0]);
            if (Elsewhere.TryGetValue(path, out var file))
                return new TestServer.Response { Status = 200, Body = file };
            var authorization = request.Headers.TryGetValue("Authorization", out var sent) ? sent : null;
            if (path.StartsWith("/objects/"))
                return Token != null && authorization != null
                    ? TestServer.Response.Text(400, "<Error><Code>InvalidArgument</Code></Error>")
                    : Object(objects[path.Substring("/objects/".Length)], request);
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
            return found.Length == 0
                ? NotFound()
                : TestServer.Response.Text(302, "Moved", ("Location", $"{Server.Url}/objects/{Sha256(found[0].Bytes)}"));
        }

        TestServer.Response Object(byte[] bytes, TestServer.Request request)
        {
            if (FailingObjects > 0)
            {
                FailingObjects--;
                return TestServer.Response.Text(503, "Busy");
            }
            if (!request.Headers.TryGetValue("Range", out var range))
                return new TestServer.Response { Status = 200, Body = bytes };
            var start = int.Parse(range.Substring("bytes=".Length).TrimEnd('-'));
            return new TestServer.Response
            {
                Status = 206,
                Body = bytes.Skip(start).ToArray(),
                Headers = new[] { ("Content-Range", $"bytes {start}-{bytes.Length - 1}/{bytes.Length}") },
            };
        }

        static TestServer.Response NotFound() => TestServer.Response.Text(404, "{\"error\":\"not_found\"}");
    }
}
