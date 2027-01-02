using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace Toaba.Tests
{
    /// <summary>A WebSocket server on localhost for one connection, as Unity's HttpListener can't accept any.</summary>
    internal sealed class LiveServer : IDisposable
    {
        const byte Text = 0x81;
        const byte CloseFrame = 0x88;

        readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        readonly ManualResetEventSlim connected = new ManualResetEventSlim();
        NetworkStream stream;

        public ConcurrentQueue<string> Received { get; } = new ConcurrentQueue<string>();

        /// <summary>The code the game closed with.</summary>
        public int? CloseCode { get; private set; }

        public string Url { get; }

        public LiveServer()
        {
            listener.Start();
            Url = $"ws://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/v1/connect";
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public void Send(string text) => Send(Text, Encoding.UTF8.GetBytes(text));

        public void Close() => Send(CloseFrame, new byte[] { 1000 >> 8, 1000 & 0xff });

        public void Dispose()
        {
            listener.Stop();
            stream?.Dispose();
        }

        void Send(byte kind, byte[] content)
        {
            connected.Wait(TimeSpan.FromSeconds(5));
            var size = content.Length < 126
                ? new[] { (byte)content.Length }
                : new byte[] { 126, (byte)(content.Length >> 8), (byte)content.Length };
            var frame = new[] { kind }.Concat(size).Concat(content).ToArray();
            stream.Write(frame, 0, frame.Length);
        }

        void Serve()
        {
            try
            {
                stream = listener.AcceptTcpClient().GetStream();
                Greet();
                connected.Set();
                while (true)
                {
                    var kind = Read(1)[0];
                    int size = Read(1)[0] & 0x7f;
                    if (size == 126)
                        size = Read(2).Aggregate(0, (sum, part) => sum << 8 | part);
                    var mask = Read(4);
                    var content = Read(size).Select((part, at) => (byte)(part ^ mask[at % 4])).ToArray();
                    if (kind == CloseFrame)
                    {
                        CloseCode = content[0] << 8 | content[1];
                        return;
                    }
                    Received.Enqueue(Encoding.UTF8.GetString(content));
                }
            }
            catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException)
            {
            }
        }

        void Greet()
        {
            var request = "";
            while (!request.EndsWith("\r\n\r\n"))
                request += (char)Read(1)[0];
            var key = Regex.Match(request, "Sec-WebSocket-Key: (.+)\r\n", RegexOptions.IgnoreCase).Groups[1].Value;
            using var sha1 = SHA1.Create();
            var accept = Convert.ToBase64String(sha1.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
            var answer = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            stream.Write(answer, 0, answer.Length);
        }

        byte[] Read(int count)
        {
            var read = new byte[count];
            for (var at = 0; at < count;)
            {
                var got = stream.Read(read, at, count - at);
                if (got == 0)
                    throw new IOException("The game is gone.");
                at += got;
            }
            return read;
        }
    }
}
