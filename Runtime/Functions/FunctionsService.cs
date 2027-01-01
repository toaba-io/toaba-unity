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
        const long KeptSeconds = 23 * 60 * 60;
        const string GameDataHeader = "X-Toaba-Game-Data";
        const string LiveHeader = "X-Toaba-LiveOps";
        const string StateHeader = "X-Toaba-State-Revision";
        const string ChangedHeader = "X-Toaba-State-Changed";
        const string KeyHeader = "Idempotency-Key";

        readonly PlayersService players;
        readonly SavedValues savedValues;
        readonly Func<GameDataService> gameData;
        readonly Func<StateService> state;
        readonly Retries retries;
        readonly Action<string> log;
        readonly bool development;
        readonly HashSet<string> sending = new HashSet<string>();
        (string, string) warned;

        internal FunctionsService(
            Retries retries,
            PlayersService players,
            SavedValues savedValues,
            Func<GameDataService> gameData,
            Func<StateService> state,
            Action<string> log = null)
        {
            this.players = players;
            this.savedValues = savedValues;
            this.gameData = gameData;
            this.state = state;
            this.retries = retries;
            this.log = log ?? Debug.LogWarning;
            development = Debug.isDebugBuild;
        }

        /// <summary>
        /// Calls a function by its name with the route values filled in, such as <c>players/42/score</c>. The fields or
        /// dictionary entries of <paramref name="args"/> are its parameters; null ones are left out. The answer is read
        /// as <typeparamref name="T"/>, or returned as plain text for <c>string</c>.
        /// The function runs once: without an answer the SDK asks again, for up to about two minutes in the foreground.
        /// After a <c>network_error</c> or a cancelled call, the same call or <see cref="ResumeAsync"/> gets the answer.
        /// A loaded <see cref="State"/> is updated before the call returns; if that fails, it catches up later.
        /// </summary>
        /// <exception cref="ToabaException">
        /// The function's own error, or one of <see cref="ErrorCodes"/>, such as <c>insufficient_quantity</c> or
        /// <c>game_data_changed</c>. <c>network_error</c>: no answer arrived, or another player signed in.
        /// <c>not_signed_in</c>: no player is signed in.
        /// </exception>
        public Awaitable<T> CallAsync<T>(string name, object args = null, CancellationToken cancellation = default) =>
            CallAsync<T>(name, null, args, cancellation);

        /// <inheritdoc cref="CallAsync{T}(string, object, CancellationToken)"/>
        public Awaitable CallAsync(string name, object args = null, CancellationToken cancellation = default) =>
            CallAsync(name, null, args, cancellation);

        /// <summary>
        /// Calls a function by its route, such as <c>shop/{id}</c>, with the values of <paramref name="routeValues"/>
        /// filled in and escaped. Generated methods use it. Otherwise as <see cref="CallAsync{T}(string, object, CancellationToken)"/>.
        /// </summary>
        /// <exception cref="ArgumentException">A route value is missing or empty.</exception>
        public async Awaitable<T> CallAsync<T>(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            (await SendAsync(route, routeValues, args, cancellation)).TextOrBody<T>();

        /// <inheritdoc cref="CallAsync{T}(string, IReadOnlyDictionary{string, object}, object, CancellationToken)"/>
        public async Awaitable CallAsync(
            string route, IReadOnlyDictionary<string, object> routeValues, object args, CancellationToken cancellation) =>
            await SendAsync(route, routeValues, args, cancellation);

        /// <summary>
        /// Gets the answers the game missed, such as when it closed or lost its connection, in the order of the calls.
        /// Call it after sign-in at launch. Each function still runs once. A call without an answer is kept for about a
        /// day. When cancelled, it returns the answers it has.
        /// </summary>
        /// <exception cref="ToabaException"><c>not_signed_in</c>: no player is signed in.</exception>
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
                var answer = await AskAsync(player, call, Retries.CallSeconds, cancellation);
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

            async Awaitable<ApiResponse> AskOnceAsync()
            {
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
                finally
                {
                    if (held != null)
                        await held.AnsweredAsync(player, revision, changed);
                }
            }

            return await retries.RunAsync(player, AskOnceAsync, Unanswered, askingSeconds, cancellation);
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
