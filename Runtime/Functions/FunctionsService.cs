using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using Toaba.Http;
using UnityEngine;
using UnityEngine.Scripting;

namespace Toaba
{
    /// <summary>The app's functions, called as the signed-in player.</summary>
    public sealed class FunctionsService
    {
        const double AskingSeconds = 120;
        const long KeptSeconds = 23 * 60 * 60;
        const string GameDataHeader = "X-Toaba-Game-Data";
        const string LiveHeader = "X-Toaba-LiveOps";
        const string StateHeader = "X-Toaba-State-Revision";
        const string ChangedHeader = "X-Toaba-State-Changed";
        const string KeyHeader = "Idempotency-Key";

        readonly ApiClient api;
        readonly PlayersService players;
        readonly SavedValues savedValues;
        readonly Func<GameDataService> gameData;
        readonly Func<StateService> state;
        readonly Action<string> log;
        readonly bool development;
        readonly HashSet<string> sending = new HashSet<string>();
        (string, string) warned;

        /// <param name="gameData">The game data service, if the game uses one.</param>
        /// <param name="state">The player's state, if the game uses it.</param>
        internal FunctionsService(
            ApiClient api,
            PlayersService players,
            SavedValues savedValues,
            Func<GameDataService> gameData,
            Func<StateService> state,
            Action<string> log = null)
        {
            this.api = api;
            this.players = players;
            this.savedValues = savedValues;
            this.gameData = gameData;
            this.state = state;
            this.log = log ?? Debug.LogWarning;
            development = Debug.isDebugBuild;
        }

        /// <summary>
        /// Calls the function <paramref name="name"/>, which carries its route's values, such as
        /// <c>players/42/score</c>, and returns its answer as <typeparamref name="T"/>, or as its text for <c>string</c>. The fields of
        /// <paramref name="args"/>, or its entries when it is a dictionary, are the function's parameters,
        /// by name; null ones are left out. The function runs once per call, even when the connection
        /// drops: the SDK asks again, for up to about two minutes, and gets the same answer. If a call
        /// ends without an answer, call it again with the same arguments: the function still runs once,
        /// and you get its answer. Cancelling stops the waiting, and the function still runs: call again, or
        /// <see cref="ResumeAsync"/>, to get its answer. When the player's <see cref="State"/> is
        /// loaded, the call returns after the state has caught up with what the function changed; if
        /// catching up fails, the call still returns, and the state catches up at the next call or
        /// when the app returns to the foreground.
        /// </summary>
        /// <exception cref="ToabaException">
        /// The function's own error code, or <c>insufficient_quantity</c>, <c>not_found</c>,
        /// <c>record_limit_exceeded</c>, <c>game_data_changed</c>, <c>validation_failed</c>,
        /// <c>function_failed</c>, <c>function_not_found</c> or <c>invocation_limit_reached</c>;
        /// <c>network_error</c> after two minutes without an answer; <see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.
        /// </exception>
        public Awaitable<T> CallAsync<T>(string name, object args = null, CancellationToken cancellation = default) =>
            CallAsync<T>(name, null, args, cancellation);

        /// <inheritdoc cref="CallAsync{T}(string, object, CancellationToken)"/>
        public Awaitable CallAsync(string name, object args = null, CancellationToken cancellation = default) =>
            CallAsync(name, null, args, cancellation);

        /// <summary>
        /// Calls the function at <paramref name="route"/>, such as <c>shop/{id}</c>, with each
        /// <c>{value}</c> filled from <paramref name="routeValues"/> and escaped:
        /// <c>CallAsync&lt;Offer&gt;("shop/{id}", new Dictionary&lt;string, object&gt; { ["id"] = 42 }, args, cancellation)</c>.
        /// The generated methods call this, and <see cref="ResumedCall.Is"/> compares with the route.
        /// Otherwise as <see cref="CallAsync{T}(string, object, CancellationToken)"/>.
        /// </summary>
        /// <exception cref="ArgumentException">When a value of the route is missing or empty.</exception>
        public async Awaitable<T> CallAsync<T>(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            await SendAsync(route, routeValues, args, cancellation) is var answer && typeof(T) == typeof(string)
                ? (T)(object)answer.Text
                : answer.Body<T>();

        /// <inheritdoc cref="CallAsync{T}(string, IReadOnlyDictionary{string, object}, object, CancellationToken)"/>
        public async Awaitable CallAsync(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            await SendAsync(route, routeValues, args, cancellation);

        /// <summary>
        /// Gets the answers of the signed-in player's calls the game didn't get, such as when it closed
        /// or lost its connection, in the order they were made. Each function still runs once. Call it
        /// after sign-in at launch, and again whenever the game wants to collect answers, such as when
        /// the connection comes back. A call that gets no answer stays for next time; calls older than
        /// about a day are dropped. Cancelled, it returns the answers it got so far.
        /// </summary>
        /// <exception cref="ToabaException"><see cref="ErrorCodes.NotSignedIn"/> when no player is signed in.</exception>
        public async Awaitable<IReadOnlyList<ResumedCall>> ResumeAsync(CancellationToken cancellation = default)
        {
            var player = await players.SignedInPlayerAsync();
            var finished = new List<ResumedCall>();
            foreach (var call in Saved(player))
            {
                if (!Idle(call) || Saved(player).All(saved => saved.Key != call.Key))
                    continue;
                sending.Add(call.Key);
                try
                {
                    finished.Add(new ResumedCall(call, await AskAsync(player, call, 0, cancellation), null));
                }
                catch (ToabaException error) when (!Unanswered(error))
                {
                    finished.Add(new ResumedCall(call, null, error));
                }
                catch (Exception error) when (error is OperationCanceledException or ToabaException { Code: ErrorCodes.NetworkError })
                {
                    break;
                }
                catch (ToabaException)
                {
                }
                finally
                {
                    sending.Remove(call.Key);
                }
            }
            Save(player, Saved(player).Where(call => finished.All(done => done.Key != call.Key)));
            return finished;
        }

        static string Filled(string route, IReadOnlyDictionary<string, object> values) =>
            string.Join("/", route.Split('/').Select(segment => segment.StartsWith("{") && segment.EndsWith("}")
                ? Uri.EscapeDataString(Value(values, segment.Substring(1, segment.Length - 2)))
                : segment));

        static string Value(IReadOnlyDictionary<string, object> values, string name) =>
            values != null && values.TryGetValue(name, out var value)
            && Convert.ToString(value, CultureInfo.InvariantCulture) is { Length: > 0 } text
                ? text
                : throw new ArgumentException($"The route needs a value for {name}.", "routeValues");

        async Awaitable<ApiResponse> SendAsync(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation)
        {
            var name = Filled(route, routeValues);
            var player = await players.SignedInPlayerAsync();
            var body = args is IDictionary<string, object> fields
                ? fields.Where(field => field.Value != null).ToDictionary(field => field.Key, field => field.Value)
                : args;
            var json = body == null ? null : Json.Serialize(body);
            var saved = Saved(player);
            var call = saved.FirstOrDefault(other => other.Name == name && other.Body == json && Idle(other))
                       ?? Start(player, saved, new PendingCall
                       {
                           Key = Guid.NewGuid().ToString(),
                           Name = name,
                           Route = route,
                           Values = routeValues == null ? null : Json.Serialize(routeValues),
                           Body = json,
                           Started = PlayersService.Now,
                       });
            sending.Add(call.Key);
            try
            {
                var answer = await AskAsync(player, call, AskingSeconds, cancellation);
                Remove(player, call);
                return answer;
            }
            catch (ToabaException error) when (!Unanswered(error))
            {
                Remove(player, call);
                throw;
            }
            catch (ToabaException error)
            {
                throw new ToabaException(ErrorCodes.NetworkError, $"The call got no answer ({error.Code}: {error.Message}).");
            }
            finally
            {
                sending.Remove(call.Key);
            }
        }

        PendingCall Start(string player, List<PendingCall> saved, PendingCall call)
        {
            Save(player, saved.Append(call));
            return call;
        }

        async Awaitable<ApiResponse> AskAsync(string player, PendingCall call, double askingSeconds, CancellationToken cancellation)
        {
            var data = gameData();
            var held = state();
            WarnOnOtherChannel(data);
            var headers = new Dictionary<string, string> { [KeyHeader] = call.Key };
            if (data?.Current?.ManifestSha256 is { } loaded)
                headers[GameDataHeader] = loaded;
            if (data?.LiveVersion(player) is { } version)
                headers[LiveHeader] = version;
            var path = "/v1/functions/" + call.Name.TrimStart('/');
            var body = call.Body == null ? null : new JRaw(call.Body);
            var start = api.Realtime;
            for (var sent = 0; ; sent++)
            {
                if (players.PlayerId != player)
                    throw new ToabaException(ErrorCodes.NetworkError, "The player changed before the call was answered.");
                string revision = null;
                string changed = null;
                var request = new RequestOptions
                {
                    Headers = headers,
                    Answered = header =>
                    {
                        revision = header(StateHeader);
                        changed = header(ChangedHeader);
                        data?.Answered(header(GameDataHeader), header(LiveHeader), changed);
                    },
                };
                try
                {
                    return await players.SendAuthorizedAsync("POST", path, body, cancellation, request);
                }
                catch (ToabaException error) when (Unanswered(error))
                {
                    var wait = TimeSpan.FromSeconds(1 << Math.Min(sent, 3));
                    if (api.Realtime - start + wait.TotalSeconds > askingSeconds)
                        throw;
                    await api.WaitAsync(wait, cancellation);
                }
                finally
                {
                    if (held != null)
                        await held.AnsweredAsync(player, revision, changed);
                }
            }
        }

        static bool Unanswered(ToabaException error) =>
            error.Code is ErrorCodes.NetworkError or ErrorCodes.IdempotencyKeyInUse or ErrorCodes.FunctionConflict
            || error.Status is 429 or 502 or 503 or 504;

        static bool Fresh(PendingCall call) => PlayersService.Now - call.Started is >= 0 and < KeptSeconds;

        internal static string CallsKey(string player) => player + ".calls";

        List<PendingCall> Saved(string player) =>
            (savedValues.Load<List<PendingCall>>(CallsKey(player)) ?? new List<PendingCall>()).Where(Fresh).ToList();

        void Save(string player, IEnumerable<PendingCall> calls) => savedValues.Save(CallsKey(player), calls.ToList());

        bool Idle(PendingCall call) => !sending.Contains(call.Key);

        void Remove(string player, PendingCall call) => Save(player, Saved(player).Where(other => other.Key != call.Key));

        void WarnOnOtherChannel(GameDataService data)
        {
            if (!development || data?.Channel is not { } loaded || loaded == players.Channel || warned == (loaded, players.Channel))
                return;
            warned = (loaded, players.Channel);
            log($"Game data is from channel {loaded}, but this player is in {players.Channel}. Apply the update.");
        }
    }

    [Preserve]
    internal sealed class PendingCall
    {
        public string Key;
        public string Name;
        public string Route;
        public string Values;
        public string Body;
        public long Started;
    }
}
