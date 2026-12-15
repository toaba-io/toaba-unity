using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Toaba.Http;

namespace Toaba.Tests
{
    /// <summary>A Toaba API whose files redirect to stored objects named by their SHA-256, as object storage serves them.</summary>
    internal abstract class ObjectBackend : IDisposable
    {
        readonly Dictionary<string, byte[]> objects = new Dictionary<string, byte[]>();

        public TestServer Server { get; }

        /// <summary>How many of the next object requests answer 503.</summary>
        public int FailingObjects;

        /// <summary>Bytes served in place of a hash's own.</summary>
        public Dictionary<string, byte[]> Tampered { get; } = new Dictionary<string, byte[]>();

        /// <summary>A folder for the files on the device, deleted with the backend.</summary>
        public string Folder { get; } = Path.Combine(Path.GetTempPath(), "toaba-" + Guid.NewGuid().ToString("N"));

        protected ObjectBackend() => Server = new TestServer { Respond = Answer };

        public virtual void Dispose()
        {
            Server.Dispose();
            if (Directory.Exists(Folder))
                Directory.Delete(Folder, true);
        }

        /// <summary>A client of this backend whose waits return at once and are recorded.</summary>
        public ApiClient Api(List<TimeSpan> waits = null) =>
            new ApiClient("pk_test", Server.Url, Instant.Wait(waits ?? new List<TimeSpan>()));

        /// <summary>The requests for stored objects, or for the one with a hash.</summary>
        public TestServer.Request[] ObjectRequests(string sha256 = null) => Server.Requests
            .Where(request => request.Path.StartsWith("/objects/" + sha256))
            .ToArray();

        public byte[] Object(string sha256) => objects[sha256];

        public static string Sha256(string content) => Sha256(Encoding.UTF8.GetBytes(content));

        public static string Sha256(byte[] bytes) => Crypto.Hex(Crypto.Sha256(bytes));

        protected string Store(byte[] bytes)
        {
            var sha256 = Sha256(bytes);
            objects[sha256] = bytes;
            return sha256;
        }

        protected bool Has(string sha256) => objects.ContainsKey(sha256);

        protected TestServer.Response Redirect(string sha256) =>
            TestServer.Response.Text(302, "Moved", ("Location", $"{Server.Url}/objects/{sha256}"));

        protected static TestServer.Response NotFound() => TestServer.Response.Text(404, "{\"error\":\"not_found\"}");

        /// <summary>Answers a request for anything but a stored object.</summary>
        protected abstract TestServer.Response Respond(TestServer.Request request, string path);

        /// <summary>Whether object storage refuses the request, as it does one that carries a token.</summary>
        protected virtual bool Refuses(TestServer.Request request) => false;

        TestServer.Response Answer(TestServer.Request request)
        {
            var path = Uri.UnescapeDataString(request.Target.Split('?')[0]);
            if (!path.StartsWith("/objects/"))
                return Respond(request, path);
            if (Refuses(request))
                return TestServer.Response.Text(400, "<Error><Code>InvalidArgument</Code></Error>");
            if (FailingObjects > 0)
            {
                FailingObjects--;
                return TestServer.Response.Text(503, "Busy");
            }
            var sha256 = path.Substring("/objects/".Length);
            var bytes = Tampered.TryGetValue(sha256, out var tampered) ? tampered : objects[sha256];
            if (!request.Headers.TryGetValue("Range", out var range))
                return new TestServer.Response { Status = 200, Body = bytes };
            var start = int.Parse(range.Substring("bytes=".Length).TrimEnd('-'));
            return new TestServer.Response
            {
                Status = 206,
                Body = bytes.Skip(start).ToArray(),
                Headers = new[] { ("Content-Range", $"bytes {start}-{bytes.Length - 1}/{bytes.Length}") },
            };
        }
    }
}
