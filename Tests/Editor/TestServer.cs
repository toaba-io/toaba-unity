using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Toaba.Tests
{
    /// <summary>An HTTP server on localhost that answers with queued responses.</summary>
    internal sealed class TestServer : IDisposable
    {
        public sealed class Request
        {
            public string Method;
            public string Path;
            public string Query;

            /// <summary>The path and query as sent, still percent-encoded.</summary>
            public string Target;
            public Dictionary<string, string> Headers;
            public string Body => Encoding.UTF8.GetString(Bytes);
            public byte[] Bytes;
        }

        public sealed class Response
        {
            public int Status;
            public byte[] Body = Array.Empty<byte>();
            public (string Name, string Value)[] Headers = Array.Empty<(string, string)>();

            public bool Dropped;

            /// <summary>When set, the response is sent once this completes, and other requests are answered meanwhile.</summary>
            public Task After;

            public static Response Drop() => new Response { Dropped = true };

            public static Response NotFound() => Text(404, "{\"error\":\"not_found\"}");

            public static Response Text(int status, string body, params (string Name, string Value)[] headers) =>
                new Response { Status = status, Body = Encoding.UTF8.GetBytes(body), Headers = headers };
        }

        readonly HttpListener listener = new HttpListener();
        readonly Queue<Response> answers = new Queue<Response>();
        readonly List<Request> requests = new List<Request>();

        public string Url { get; }

        /// <summary>When set, answers every request in place of the queued responses.</summary>
        public Func<Request, Response> Respond;

        public TestServer()
        {
            Url = $"http://127.0.0.1:{FreePort()}";
            listener.Prefixes.Add(Url + "/");
            listener.Start();
            new Thread(Serve) { IsBackground = true }.Start();
        }

        public Response Answer(int status, string body, params (string Name, string Value)[] headers)
        {
            var answer = Response.Text(status, body, headers);
            lock (answers)
                answers.Enqueue(answer);
            return answer;
        }

        public void AnswerNotFound()
        {
            lock (answers)
                answers.Enqueue(Response.NotFound());
        }

        public IReadOnlyList<Request> Requests
        {
            get
            {
                lock (requests)
                    return requests.ToList();
            }
        }

        /// <summary>Forgets the requests received so far.</summary>
        public void ClearRequests()
        {
            lock (requests)
                requests.Clear();
        }

        public void Dispose() => listener.Close();

        void Serve()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = listener.GetContext();
                }
                catch (Exception error) when (error is HttpListenerException || error is ObjectDisposedException)
                {
                    return;
                }

                var request = context.Request;
                using var body = new MemoryStream();
                request.InputStream.CopyTo(body);
                var received = new Request
                {
                    Method = request.HttpMethod,
                    Path = request.Url.AbsolutePath,
                    Query = request.Url.Query,
                    Target = request.RawUrl,
                    Headers = request.Headers.AllKeys.ToDictionary(
                        name => name, name => request.Headers[name], StringComparer.OrdinalIgnoreCase),
                    Bytes = body.ToArray(),
                };
                lock (requests)
                    requests.Add(received);

                Response answer;
                if (Respond != null)
                    answer = Respond(received);
                else
                    lock (answers)
                        answer = answers.Dequeue();
                if (answer.After == null)
                    Send(context.Response, answer);
                else
                    answer.After.ContinueWith(_ => Send(context.Response, answer));
            }
        }

        static void Send(HttpListenerResponse response, Response answer)
        {
            if (answer.Dropped)
            {
                // Closing before any byte is sent would still send a 200.
                response.ContentLength64 = 2;
                response.OutputStream.Write(new byte[1], 0, 1);
                response.Abort();
                return;
            }
            response.StatusCode = answer.Status;
            foreach (var (name, value) in answer.Headers)
                response.Headers[name] = value;
            response.ContentLength64 = answer.Body.Length;
            response.OutputStream.Write(answer.Body, 0, answer.Body.Length);
            response.Close();
        }

        static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
