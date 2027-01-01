using System;
using System.Threading;
using Toaba.Http;
using UnityEngine;

namespace Toaba
{
    /// <summary>
    /// Sends a request again until Toaba answers it. The pauses grow and have random lengths, so games don't
    /// all come back at once after an outage.
    /// </summary>
    internal sealed class Retries
    {
        /// <summary>How long a call the game waits for is sent again.</summary>
        public const double CallSeconds = 120;

        const double LongestPauseSeconds = 30;

        readonly ApiClient api;
        readonly PlayersService players;
        readonly System.Random random = new System.Random();
        CancellationTokenSource untilReturn = new CancellationTokenSource();
        double? leftAt; // in ApiClient.Realtime seconds
        double awaySeconds;

        public Retries(ApiClient api, PlayersService players, AppLifecycle lifecycle = null)
        {
            this.api = api;
            this.players = players;
            if (lifecycle == null)
                return;
            lifecycle.Paused += () => leftAt = api.Realtime;
            lifecycle.Resumed += () =>
            {
                (awaySeconds, leftAt) = (api.Realtime - ForegroundSeconds, null);
                var returned = untilReturn;
                untilReturn = new CancellationTokenSource();
                returned.Cancel();
            };
        }

        double ForegroundSeconds => (leftAt ?? api.Realtime) - awaySeconds;

        /// <summary>
        /// Sends as <paramref name="player"/> until the error isn't <paramref name="unanswered"/>, for at most
        /// <paramref name="seconds"/> in the foreground, then throws the last error. When the game returns to
        /// the foreground it sends at once.
        /// </summary>
        public async Awaitable<T> RunAsync<T>(
            string player, Func<Awaitable<T>> send, Func<ToabaException, bool> unanswered, double seconds, CancellationToken cancellation = default)
        {
            var start = ForegroundSeconds;
            for (var sent = 0; ; sent++)
            {
                if (players.PlayerId != player)
                    throw new ToabaException(ErrorCodes.NetworkError, "The player changed before the call was answered.");
                var returned = untilReturn.Token;
                try
                {
                    return await send();
                }
                catch (ToabaException error) when (unanswered(error))
                {
                    var pause = Math.Min(Math.Pow(2, sent), LongestPauseSeconds) * (1 + random.NextDouble()) / 2;
                    if (ForegroundSeconds - start + pause > seconds)
                        throw;
                    await PauseAsync(TimeSpan.FromSeconds(pause), returned, cancellation);
                }
            }
        }

        async Awaitable PauseAsync(TimeSpan pause, CancellationToken returned, CancellationToken cancellation)
        {
            using var ended = CancellationTokenSource.CreateLinkedTokenSource(returned, cancellation);
            try
            {
                await api.WaitAsync(pause, ended.Token);
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
            }
        }
    }
}
