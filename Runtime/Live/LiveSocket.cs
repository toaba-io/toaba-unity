using System;
using System.Runtime.InteropServices;
#if UNITY_EDITOR || !UNITY_WEBGL
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
#endif

namespace Toaba
{
    /// <summary>
    /// One WebSocket, which sends its greeting once it's open. It answers pings by itself, so a loading screen or a hidden
    /// tab doesn't cost the connection.
    /// </summary>
    internal interface ILiveSocket
    {
        /// <summary>The next message received, in order.</summary>
        bool TryReceive(out string text);

        /// <summary>Whether the connection is over. Messages can still be left to receive.</summary>
        bool Ended { get; }

        /// <summary>Does nothing when the connection is over.</summary>
        void Send(string text);

        void Close();
    }

    internal static class LiveSocket
    {
        public static ILiveSocket Open(string url, string greeting) =>
#if !UNITY_EDITOR && UNITY_WEBGL
            new BrowserSocket(url, greeting);
#else
            new NetSocket(url, greeting);
#endif
    }

#if !UNITY_EDITOR && UNITY_WEBGL
    internal sealed class BrowserSocket : ILiveSocket
    {
        readonly int id;

        public BrowserSocket(string url, string greeting) => id = ToabaLiveOpen(url, greeting, LiveMessage.Pong);

        public bool TryReceive(out string text) => (text = ToabaLiveReceive(id)) != null;

        public bool Ended => ToabaLiveEnded(id) != 0;

        public void Send(string text) => ToabaLiveSend(id, text);

        public void Close() => ToabaLiveClose(id);

        [DllImport("__Internal")]
        static extern int ToabaLiveOpen(string url, string greeting, string pong);

        [DllImport("__Internal")]
        static extern string ToabaLiveReceive(int id);

        [DllImport("__Internal")]
        static extern int ToabaLiveEnded(int id);

        [DllImport("__Internal")]
        static extern void ToabaLiveSend(int id, string text);

        [DllImport("__Internal")]
        static extern void ToabaLiveClose(int id);
    }
#else
    internal sealed class NetSocket : ILiveSocket
    {
        static readonly TimeSpan CloseTime = TimeSpan.FromSeconds(2);

        readonly ClientWebSocket socket = new ClientWebSocket();
        readonly CancellationTokenSource closed = new CancellationTokenSource();
        readonly ConcurrentQueue<string> received = new ConcurrentQueue<string>();
        readonly SemaphoreSlim sending = new SemaphoreSlim(1);
        readonly Task running;

        public NetSocket(string url, string greeting)
        {
            // Toaba's own pings keep the connection alive.
            socket.Options.KeepAliveInterval = TimeSpan.Zero;
            running = Task.Run(() => RunAsync(url, greeting));
        }

        public bool TryReceive(out string text) => received.TryDequeue(out text);

        public bool Ended => running.IsCompleted;

        public void Send(string text) => Task.Run(() => SendAsync(text));

        public void Close() => Task.Run(async () =>
        {
            try
            {
                using var time = new CancellationTokenSource(CloseTime);
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "", time.Token);
            }
            catch (Exception)
            {
                // Not open yet, or over already.
            }
            closed.Cancel();
        });

        async Task RunAsync(string url, string greeting)
        {
            try
            {
                await socket.ConnectAsync(new Uri(url), closed.Token);
                await SendAsync(greeting);
                while (await ReceiveAsync() is { } text)
                {
                    if (LiveMessage.IsPing(text))
                        await SendAsync(LiveMessage.Pong);
                    received.Enqueue(text);
                }
            }
            catch (Exception)
            {
                // However it ended, the game connects again.
            }
            finally
            {
                socket.Dispose();
            }
        }

        async Task SendAsync(string text)
        {
            await sending.WaitAsync();
            try
            {
                await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(text)), WebSocketMessageType.Text, true, closed.Token);
            }
            catch (Exception)
            {
                // Receiving finds out too, and ends the connection.
            }
            finally
            {
                sending.Release();
            }
        }

        // Null when Toaba closed the connection.
        async Task<string> ReceiveAsync()
        {
            var part = new ArraySegment<byte>(new byte[4096]);
            using var message = new MemoryStream();
            while (true)
            {
                var result = await socket.ReceiveAsync(part, closed.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                    return null;
                message.Write(part.Array, 0, result.Count);
                if (result.EndOfMessage)
                    return Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length);
            }
        }
    }
#endif
}
