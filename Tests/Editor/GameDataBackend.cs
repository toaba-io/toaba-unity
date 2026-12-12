using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>Toaba's game data API for app_1's production bookmark, also its default: the deploy it serves and the files by hash.</summary>
    internal sealed class GameDataBackend : ObjectBackend
    {
        public const string Bookmark = "/v1/game_data/apps/app_1/bookmarks/production";
        public const string Default = "/v1/game_data/apps/app_1/default_bookmark";
        public const string Files = "/v1/game_data/apps/app_1/files/";
        public const string DeployTime = "2026-11-15T10:42:07.120000Z";

        string bookmark;

        /// <summary>The oldest build the next deploy takes, or null for none.</summary>
        public string MinClientVersion;

        /// <summary>The format of the next deploy's files.</summary>
        public int Format = 1;

        /// <summary>Hashes the files route no longer finds.</summary>
        public HashSet<string> Gone { get; } = new HashSet<string>();

        /// <summary>Runs once, after the next bookmark is answered.</summary>
        public Action AfterBookmark;

        /// <summary>The hash of each part of the last deploy, by template and part.</summary>
        public Dictionary<(long, int), string> Parts { get; } = new Dictionary<(long, int), string>();

        /// <summary>The definitions hash of every deploy.</summary>
        public string Definitions => Sha256(Json.Serialize(new { Format }));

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
            StoreJson(new { Format });
            var templates = parts.GroupBy(part => part.Template).OrderBy(template => template.Key).Select(template => new
            {
                Id = template.Key,
                Parts = template.OrderBy(part => part.Part).Select(part =>
                {
                    var sha256 = StoreJson(new { Format, part.Template, part.Part, part.Instances });
                    Parts[(part.Template, part.Part)] = sha256;
                    return new { part.Part, Count = part.Instances.Length, Sha256 = sha256, SizeBytes = Object(sha256).Length };
                }).ToArray(),
            }).ToArray();
            var manifest = StoreJson(new
            {
                Format,
                Change = change,
                Templates = templates,
                Definitions = new { Sha256 = Definitions, SizeBytes = Object(Definitions).Length },
            });
            bookmark = Json.Serialize(new
            {
                Data = new
                {
                    Id = "production",
                    Change = new { Id = change, DeployTime },
                    MinClientVersion,
                    Manifest = new { Sha256 = manifest, SizeBytes = Object(manifest).Length },
                },
            });
            return manifest;
        }

        public TestServer.Request[] BookmarkRequests(string route = Bookmark) =>
            Server.Requests.Where(request => request.Path == route).ToArray();

        string StoreJson(object file) => Store(Encoding.UTF8.GetBytes(Json.Serialize(file)));

        protected override TestServer.Response Respond(TestServer.Request request, string path)
        {
            if (path == Bookmark || path == Default)
            {
                if (bookmark == null)
                    return NotFound();
                var answer = TestServer.Response.Text(200, bookmark);
                AfterBookmark?.Invoke();
                AfterBookmark = null;
                return answer;
            }
            if (!path.StartsWith(Files))
                return NotFound();
            var sha256 = path.Substring(Files.Length);
            return Gone.Contains(sha256) || !Has(sha256) ? NotFound() : Redirect(sha256);
        }
    }
}
