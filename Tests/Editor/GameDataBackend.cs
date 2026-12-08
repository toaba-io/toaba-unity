using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>Toaba's game data API for app_1's production bookmark: the deploy it serves and the files by hash.</summary>
    internal sealed class GameDataBackend : IDisposable
    {
        public const string Bookmark = "/v1/game_data/apps/app_1/bookmarks/production";
        public const string Files = "/v1/game_data/apps/app_1/files/";
        public const string DeployTime = "2026-11-15T10:42:07.120000Z";

        readonly Dictionary<string, byte[]> objects = new Dictionary<string, byte[]>();
        string bookmark;

        public TestServer Server { get; }

        /// <summary>The oldest build the next deploy takes, or null for none.</summary>
        public string MinClientVersion;

        /// <summary>The format of the next deploy's files.</summary>
        public int Format = 1;

        /// <summary>Hashes the files route no longer finds.</summary>
        public HashSet<string> Gone { get; } = new HashSet<string>();

        /// <summary>Bytes served in place of a hash's own.</summary>
        public Dictionary<string, byte[]> Tampered { get; } = new Dictionary<string, byte[]>();

        /// <summary>Runs once, after the next bookmark is answered.</summary>
        public Action AfterBookmark;

        /// <summary>The hash of each part of the last deploy, by template and part.</summary>
        public Dictionary<(long, int), string> Parts { get; } = new Dictionary<(long, int), string>();

        /// <summary>The last deploy's definitions hash.</summary>
        public string Definitions { get; private set; }

        /// <summary>A folder for the game data on the device, deleted with the backend.</summary>
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));

        public GameDataBackend() => Server = new TestServer { Respond = Respond };

        public void Dispose()
        {
            Server.Dispose();
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, true);
        }

        /// <summary>A client of this backend whose waits return at once and are recorded.</summary>
        public ApiClient Api(List<TimeSpan> waits) => new ApiClient("pk_test", Server.Url, Instant.Wait(waits));

        /// <summary>An instance: its number and its values by parameter ID.</summary>
        public static Dictionary<string, object> Instance(long id, params (string Id, object Value)[] values)
        {
            var instance = new Dictionary<string, object> { ["id"] = id };
            foreach (var (parameter, value) in values)
                instance[parameter] = value;
            return instance;
        }

        /// <summary>Points the bookmark at a new deploy of the parts given, and returns its manifest's hash.</summary>
        public string Deploy(string change, params (long Template, int Part, Dictionary<string, object>[] Instances)[] parts)
        {
            Parts.Clear();
            Definitions = Store(new { Format, Templates = parts.Select(part => part.Template).Distinct() });
            var templates = parts.GroupBy(part => part.Template).OrderBy(template => template.Key).Select(template => new
            {
                Id = template.Key,
                Parts = template.OrderBy(part => part.Part).Select(part =>
                {
                    var sha256 = Store(new { Format, part.Template, part.Part, part.Instances });
                    Parts[(part.Template, part.Part)] = sha256;
                    return new { part.Part, Count = part.Instances.Length, Sha256 = sha256, SizeBytes = objects[sha256].Length };
                }).ToArray(),
            }).ToArray();
            var manifest = Store(new
            {
                Format,
                Change = change,
                Templates = templates,
                Definitions = new { Sha256 = Definitions, SizeBytes = objects[Definitions].Length },
            });
            bookmark = Json.Serialize(new
            {
                Data = new
                {
                    Id = "production",
                    Change = new { Id = change, DeployTime },
                    MinClientVersion,
                    Manifest = new { Sha256 = manifest, SizeBytes = objects[manifest].Length },
                },
            });
            return manifest;
        }

        public TestServer.Request[] BookmarkRequests() =>
            Server.Requests.Where(request => request.Path == Bookmark).ToArray();

        public TestServer.Request[] ObjectRequests() =>
            Server.Requests.Where(request => request.Path.StartsWith("/objects/")).ToArray();

        string Store(object file)
        {
            var bytes = Encoding.UTF8.GetBytes(Json.Serialize(file));
            var sha256 = ContentBackend.Sha256(bytes);
            objects[sha256] = bytes;
            return sha256;
        }

        TestServer.Response Respond(TestServer.Request request)
        {
            if (request.Path == Bookmark)
            {
                if (bookmark == null)
                    return NotFound();
                var answer = TestServer.Response.Text(200, bookmark);
                AfterBookmark?.Invoke();
                AfterBookmark = null;
                return answer;
            }
            if (request.Path.StartsWith(Files))
            {
                var sha256 = request.Path.Substring(Files.Length);
                return Gone.Contains(sha256) || !objects.ContainsKey(sha256)
                    ? NotFound()
                    : TestServer.Response.Text(302, "Moved", ("Location", $"{Server.Url}/objects/{sha256}"));
            }
            if (request.Path.StartsWith("/objects/"))
            {
                var sha256 = request.Path.Substring("/objects/".Length);
                return new TestServer.Response { Status = 200, Body = Tampered.TryGetValue(sha256, out var bytes) ? bytes : objects[sha256] };
            }
            return NotFound();
        }

        static TestServer.Response NotFound() => TestServer.Response.Text(404, "{\"error\":\"not_found\"}");
    }
}
