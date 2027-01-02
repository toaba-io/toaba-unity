using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>
    /// Toaba's game data API for app_1: the bookmark each channel serves and the files by hash. It
    /// also signs players in, with the channel set, and serves the player's state.
    /// </summary>
    internal sealed class GameDataBackend : ObjectBackend
    {
        public const string Channels = "/v1/game_data/apps/app_1/channels/";
        public const string Files = "/v1/game_data/apps/app_1/files/";
        public const string DeployTime = "2026-11-15T10:42:07.120000Z";
        public const string StatePath = "/v1/state/players/me";
        public const string OffersPath = "/v1/offers/players/me";
        public const string MailsPath = "/v1/mailbox/players/me/mails";

        public GameDataBackend() => GameDefinitions.GameDataSchema_.Register_(definitionsSha256: Definitions);

        /// <summary>Also releases held list requests and the shared client.</summary>
        public override void Dispose()
        {
            ListHeld?.TrySetResult(true);
            ToabaClient.Shared = null;
            base.Dispose();
        }

        /// <summary>
        /// A new client of app_1 over the store and this backend's folder, as after the game restarts,
        /// read through the static services.
        /// </summary>
        public ToabaClient Launch(
            MemoryStore store, List<TimeSpan> waits = null, string gameVersion = "1.4.0", Action<string> log = null, AppLifecycle lifecycle = null,
            ApiClient api = null)
        {
            api ??= Api(waits);
            var client = new ToabaClient("app_1", api, store);
            client.GameData = new GameDataService("app_1", api, client.Players, client.Clock, Folder, gameVersion, log ?? (_ => { }), _ => null, lifecycle);
            ToabaClient.Shared = client;
            return client;
        }

        readonly Dictionary<string, object> bookmarks = new Dictionary<string, object>();

        /// <summary>The channel the next deploy is served to, and its bookmark.</summary>
        public (string Channel, string Bookmark) Target = ("main", "production");

        /// <summary>The player the next sign-ins are for.</summary>
        public string PlayerId = "pl_1";

        /// <summary>The revision of the player's state.</summary>
        public long Revision;

        /// <summary>Whether the player's state can't be read.</summary>
        public bool StateDown;

        /// <summary>The player's collectibles, in the order Toaba lists them.</summary>
        public List<(long Id, long Quantity, long Revision)> Collectibles { get; } = new List<(long, long, long)>();

        /// <summary>The player's counters, in the order Toaba lists them.</summary>
        public List<(long Counter, long Subject, long Value, long Revision, string UpdateTime, string ExpireTime)> Counters { get; } =
            new List<(long, long, long, long, string, string)>();

        /// <summary>The player's records, in the order Toaba lists them; a deleted one has no data.</summary>
        public List<(long Template, string Key, Dictionary<string, object> Data, long Revision, string CreateTime, string UpdateTime)> Records { get; } =
            new List<(long, string, Dictionary<string, object>, long, string, string)>();

        const int PageRows = 2;

        /// <summary>The list, collectibles, counters or records, that answers 503, or null for none.</summary>
        public string FailingList;

        /// <summary>The list whose answer is empty, as when the connection is cut, or null for none.</summary>
        public string EmptyList;

        /// <summary>When set, a list request is answered as it reaches Toaba, once this completes.</summary>
        public TaskCompletionSource<bool> ListHeld;

        /// <summary>When set, a list request is answered once this completes, and other requests meanwhile.</summary>
        public TaskCompletionSource<bool> ListDeferred;

        /// <summary>Completes when a list request is held or deferred.</summary>
        public TaskCompletionSource<bool> ListAsked { get; } = new TaskCompletionSource<bool>();

        /// <summary>The channel in the access tokens of the next sign-ins and refreshes, or null for none.</summary>
        public string PlayerChannel;

        /// <summary>How long those access tokens last.</summary>
        public int TokenSeconds = 3600;

        /// <summary>Whether refreshes answer 503.</summary>
        public bool RefreshFails;

        /// <summary>The oldest build the next deploy takes, or null for none.</summary>
        public string MinClientVersion;

        /// <summary>The format of the next deploy's files.</summary>
        public int Format = 1;

        /// <summary>Hashes the files route no longer finds.</summary>
        public HashSet<string> Gone { get; } = new HashSet<string>();

        /// <summary>What live campaigns change, by player.</summary>
        public Dictionary<string, (string Version, string ExpireTime, (long Instance, string Parameter, object Value)[] Overrides)> Live { get; } =
            new Dictionary<string, (string, string, (long, string, object)[])>();

        /// <summary>The instances campaigns made live for every player.</summary>
        public (long Instance, string Key, string EndTime)[] LiveInstances = Array.Empty<(long, string, string)>();

        /// <summary>The campaign run or step they are live in.</summary>
        public string LivePeriod = "run_1";

        /// <summary>Those that ended and that every player can still claim from.</summary>
        public (long Instance, string Key, string EndTime)[] ClaimableInstances = Array.Empty<(long, string, string)>();

        /// <summary>The gifts and resets the answers about what's live name as on their way.</summary>
        public string[] PendingEvents = Array.Empty<string>();

        /// <summary>The next deploys' files of encrypted instances.</summary>
        public (long Id, string Sealed)[][] SealedParts = Array.Empty<(long, string)[]>();

        /// <summary>Whether requests for what's live answer 503.</summary>
        public bool LiveFails;

        /// <summary>When set, what's live is answered once this completes, and other requests meanwhile.</summary>
        public TaskCompletionSource<bool> LiveDeferred;

        /// <summary>Answers calls to functions.</summary>
        public Func<TestServer.Request, TestServer.Response> Functions =
            _ => TestServer.Response.Text(404, "{\"error\":\"function_not_found\"}");

        /// <summary>What the player bought of limited offers, or null to answer 503.</summary>
        public List<(long Offer, string Period, int Count, string ResetTime)> PurchaseCounts = new List<(long, string, int, string)>();

        /// <summary>Holds the answers to what the player bought of limited offers until it is done.</summary>
        public Task CountsHeld;

        /// <summary>The state of <c>order_1</c>.</summary>
        public string OrderState = "unpaid";

        /// <summary>Answers orders.</summary>
        public Func<TestServer.Request, TestServer.Response> Orders = _ => TestServer.Response.Text(400, "{\"error\":\"offer_not_live\"}");

        /// <summary>Answers requests for the player's mail.</summary>
        public Func<TestServer.Request, TestServer.Response> Mails = _ => TestServer.Response.NotFound();

        /// <summary>Answers requests for a ticket to connect with.</summary>
        public Func<TestServer.Response> Tickets = TestServer.Response.NotFound;

        /// <summary>Runs once, after the next bookmark is answered.</summary>
        public Action AfterBookmark;

        /// <summary>The hash of each part of the last deploy, by template and part.</summary>
        public Dictionary<(long, int), string> Parts { get; } = new Dictionary<(long, int), string>();

        /// <summary>The definitions hash of every deploy.</summary>
        public string Definitions => Sha256(Json.Serialize(new { Format }));

        /// <summary>Values by parameter ID.</summary>
        public static Dictionary<string, object> Values(params (string Id, object Value)[] values)
        {
            var held = new Dictionary<string, object>();
            foreach (var (parameter, value) in values)
                held[parameter] = value;
            return held;
        }

        /// <summary>An instance: its number and its values by parameter ID.</summary>
        public static Dictionary<string, object> Instance(long id, params (string Id, object Value)[] values) =>
            Values(values.Prepend(("id", (object)id)).ToArray());

        /// <summary>An instance of template 2 with its required values.</summary>
        public static Dictionary<string, object> Hero(long id, string key, params (string Id, object Value)[] values) =>
            Instance(id, values.Prepend(("z9x8c7v6", Values(("b5n4m3q2", 1)))).Prepend(("k3x9ab2f", key)).ToArray());

        /// <summary>An instance encrypted with its key.</summary>
        public static string Seal(string key, long template, Dictionary<string, object> instance)
        {
            var json = Encoding.UTF8.GetBytes(Json.Serialize(new { Template = template, Instance = instance }));
            var content = new byte[12 + json.Length + 16];
            json.CopyTo(content, 12);
            // Encrypting and decrypting are the same operation.
            Crypto.OpenAesGcm(content, Convert.FromBase64String(key)).CopyTo(content, 12);
            return Convert.ToBase64String(content);
        }

        /// <summary>Points the target's bookmark at a new deploy of the parts given, and returns its manifest's hash.</summary>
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
            var sealedParts = SealedParts.Select(instances =>
            {
                var sha256 = StoreJson(new { Format, Instances = instances.Select(instance => new { instance.Id, instance.Sealed }) });
                return new { Count = instances.Length, Sha256 = sha256, SizeBytes = Object(sha256).Length };
            }).ToArray();
            var manifest = StoreJson(new
            {
                Format,
                Change = change,
                Templates = templates,
                Sealed = sealedParts.Length == 0 ? null : sealedParts,
                Definitions = new { Sha256 = Definitions, SizeBytes = Object(Definitions).Length },
            });
            bookmarks[Target.Channel] = new
            {
                Id = Target.Bookmark,
                Change = new { Id = change, DeployTime },
                MinClientVersion,
                Manifest = new { Sha256 = manifest, SizeBytes = Object(manifest).Length },
            };
            return manifest;
        }

        public TestServer.Request[] ChannelRequests(string channel = "main") =>
            Server.Requests.Where(request => request.Path == Channels + channel).ToArray();

        public TestServer.Request[] StateRequests() =>
            Server.Requests.Where(request => request.Path.StartsWith(StatePath)).ToArray();

        public TestServer.Request[] LiveRequests() =>
            Server.Requests.Where(request => request.Path == LiveValues.Path).ToArray();

        TestServer.Response LiveNow()
        {
            object Given((long Instance, string Key, string EndTime)[] instances) =>
                instances.Select(given => new { given.Instance, given.Key, given.EndTime, Period = LivePeriod });
            var (version, expireTime, overrides) = Live.TryGetValue(PlayerId, out var live) ? live : ("none", null, null);
            var answer = LiveFails ? TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}") : TestServer.Response.Text(200, Json.Serialize(new
            {
                Data = new
                {
                    Overrides = overrides?.Select(value => new { value.Instance, value.Parameter, value.Value }),
                    Instances = Given(LiveInstances),
                    ClaimableInstances = Given(ClaimableInstances),
                    Version = version,
                    ExpireTime = expireTime,
                    PendingEvents,
                },
            }));
            answer.After = LiveDeferred?.Task;
            return answer;
        }

        string AccessToken(string player, string channel)
        {
            string Part(object value) => Crypto.Base64Url(Encoding.UTF8.GetBytes(Json.Serialize(value)));
            var attributes = channel == null ? new Dictionary<string, string>() : new Dictionary<string, string> { ["channel"] = channel };
            return $"{Part(new { Alg = "EdDSA" })}.{Part(new { Sub = player, Attributes = attributes })}.c2ln";
        }

        // A page of the rows after the filter's revision, from the row the page token numbers.
        TestServer.Response Page(TestServer.Request request, string list, IEnumerable<(object Row, long Revision)> rows)
        {
            var answer = Listed(request, list, rows);
            if (ListDeferred != null)
            {
                answer.After = ListDeferred.Task;
                ListAsked.TrySetResult(true);
            }
            if (ListHeld != null)
            {
                ListAsked.TrySetResult(true);
                ListHeld.Task.Wait();
            }
            return answer;
        }

        TestServer.Response Listed(TestServer.Request request, string list, IEnumerable<(object Row, long Revision)> rows)
        {
            if (FailingList == list)
                return TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            if (EmptyList == list)
                return TestServer.Response.Text(200, "");
            var query = ApiClient.ParseQuery(request.Target);
            var after = query["filter"] is { } filter ? long.Parse(filter.Substring("state_revision > ".Length)) : 0;
            return Page(request, rows.Where(row => row.Revision > after).Select(row => row.Row).ToList());
        }

        /// <summary>The page of the rows the request asks for.</summary>
        public static TestServer.Response Page(TestServer.Request request, IReadOnlyCollection<object> rows)
        {
            var start = int.Parse(ApiClient.ParseQuery(request.Target)["page_token"] ?? "0");
            var end = Math.Min(start + PageRows, rows.Count);
            return TestServer.Response.Text(200, Json.Serialize(new
            {
                Data = rows.Skip(start).Take(end - start),
                NextPageToken = end < rows.Count ? end.ToString() : "",
            }));
        }

        string StoreJson(object file) => Store(Encoding.UTF8.GetBytes(Json.Serialize(file)));

        protected override TestServer.Response Respond(TestServer.Request request, string path)
        {
            if (path == PlayersService.RefreshPath && RefreshFails)
                return TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            if (path == "/v1/auth/sessions" || path == PlayersService.RefreshPath)
            {
                var player = path == "/v1/auth/sessions"
                    ? PlayerId
                    : Json.Text(Json.TryParseObject(request.Body)?["refresh_token"]).Split(':')[1];
                return TestServer.Response.Text(201, Json.Serialize(new
                {
                    Data = new
                    {
                        PlayerId = player,
                        AccessToken = AccessToken(player, PlayerChannel),
                        RefreshToken = $"rt:{player}:{Guid.NewGuid():N}",
                        AccessTokenTtlSeconds = TokenSeconds,
                    },
                }));
            }
            if (path == LiveValues.Path)
                return LiveNow();
            if (path.StartsWith("/v1/functions/"))
                return Functions(request);
            if (path == OffersPath + "/orders/order_1")
                return TestServer.Response.Text(200, Json.Serialize(new { Data = new { Id = "order_1", State = OrderState, Gives = new[] { new { Collectible = 2, Quantity = 5 } } } }));
            if (path == OffersPath + "/orders")
                return Orders(request);
            if (path == LiveUpdates.TicketsPath)
                return Tickets();
            if (path.StartsWith(MailsPath))
                return Mails(request);
            if (path == OffersPath)
            {
                if (PurchaseCounts == null)
                    return TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
                var counts = TestServer.Response.Text(200, Json.Serialize(new
                {
                    Data = new { PurchaseCounts = PurchaseCounts.Select(row => new { row.Offer, row.Period, row.Count, row.ResetTime }) },
                }));
                counts.After = CountsHeld;
                return counts;
            }
            if (StateDown && path.StartsWith(StatePath))
                return TestServer.Response.Text(503, "{\"error\":\"service_unavailable\"}");
            if (path == StatePath)
                return TestServer.Response.Text(200, Json.Serialize(new { Data = new { Revision } }));
            if (path == StatePath + "/collectibles")
                return Page(request, "collectibles", Collectibles.Select(owned => ((object)new { owned.Id, owned.Quantity }, owned.Revision)));
            if (path == StatePath + "/counters")
                return Page(request, "counters", Counters.Select(counter =>
                    ((object)new { counter.Counter, counter.Subject, counter.Value, counter.UpdateTime, counter.ExpireTime }, counter.Revision)));
            if (path == StatePath + "/records")
                return Page(request, "records", Records.Select(record =>
                    ((object)new { record.Template, record.Key, record.Data, record.CreateTime, record.UpdateTime }, record.Revision)));
            if (path.StartsWith(Channels))
            {
                var channel = path.Substring(Channels.Length);
                if (!bookmarks.TryGetValue(channel, out var bookmark))
                    return NotFound();
                var answer = TestServer.Response.Text(200, Json.Serialize(new { Data = new { Id = channel, Bookmark = bookmark } }));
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
