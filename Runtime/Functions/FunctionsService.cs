using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>The app's functions, called as the signed-in player.</summary>
    public sealed class FunctionsService
    {
        const int Attempts = 4;
        // Above the gateway's 120 s for a call.
        const int TimeoutSeconds = 125;
        const string GameDataHeader = "X-Toaba-Game-Data";

        readonly ApiClient api;
        readonly PlayersService players;
        readonly Func<GameDataService> gameData;
        readonly Action<string> log;
        readonly bool development;
        (string, string) warned;

        /// <param name="gameData">The game data service, if the game uses one.</param>
        internal FunctionsService(ApiClient api, PlayersService players, Func<GameDataService> gameData, Action<string> log = null)
        {
            this.api = api;
            this.players = players;
            this.gameData = gameData;
            this.log = log ?? Debug.LogWarning;
            development = Debug.isDebugBuild;
        }

        /// <summary>
        /// Calls the function <paramref name="name"/>, which carries its route's values, such as
        /// <c>players/42/score</c>, and returns its answer as <typeparamref name="T"/>. The fields of
        /// <paramref name="args"/>, or its entries when it is a dictionary, are the function's parameters,
        /// by name; null ones are left out. A call that reached no function, because none could take
        /// it, is sent again a few times; any other failure is thrown, as the function may have run.
        /// </summary>
        /// <exception cref="ToabaException">
        /// The function's own error code, or <c>game_data_changed</c>, <c>validation_failed</c>,
        /// <c>function_failed</c>, <c>function_not_found</c>, <c>function_interrupted</c>, <c>function_timed_out</c>,
        /// <c>game_data_unavailable</c>, <c>function_unavailable</c> or <c>network_error</c>.
        /// </exception>
        /// <exception cref="InvalidOperationException">When no player is signed in.</exception>
        public async Awaitable<T> CallAsync<T>(string name, object args = null, CancellationToken cancellation = default) =>
            (await SendAsync(name, args, cancellation)).Body<T>();

        /// <inheritdoc cref="CallAsync{T}"/>
        public async Awaitable CallAsync(string name, object args = null, CancellationToken cancellation = default) =>
            await SendAsync(name, args, cancellation);

        async Awaitable<ApiResponse> SendAsync(string name, object args, CancellationToken cancellation)
        {
            var data = gameData();
            WarnOnOtherChannel(data);
            var request = new RequestOptions
            {
                Headers = data?.Current?.ManifestSha256 is { } loaded
                    ? new Dictionary<string, string> { [GameDataHeader] = loaded }
                    : null,
                TimeoutSeconds = TimeoutSeconds,
                Answered = header => data?.Answered(header(GameDataHeader)),
            };
            var path = "/v1/functions/" + name.TrimStart('/');
            var body = args is IDictionary<string, object> fields
                ? fields.Where(field => field.Value != null).ToDictionary(field => field.Key, field => field.Value)
                : args;
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await players.SendAuthorizedAsync("POST", path, body, cancellation, request);
                }
                catch (ToabaException error) when (attempt < Attempts && error.Code == ErrorCodes.FunctionUnavailable)
                {
                    await api.WaitAsync(TimeSpan.FromSeconds(1 << (attempt - 1)), cancellation);
                }
            }
        }

        void WarnOnOtherChannel(GameDataService data)
        {
            if (!development || data?.Channel is not { } loaded || loaded == players.Channel || warned == (loaded, players.Channel))
                return;
            warned = (loaded, players.Channel);
            log($"Game data is from channel {loaded}, but this player is in {players.Channel}. Apply the update.");
        }
    }
}
