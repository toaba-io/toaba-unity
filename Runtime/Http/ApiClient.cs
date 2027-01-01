using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Scripting;

namespace Toaba.Http
{
    internal sealed class ApiClient
    {
        const string ProductionUrl = "https://api.toaba.io";
        const int TimeoutSeconds = 30;
        const int RateLimitWaits = 2;
        const int ErrorBytesMax = 64 * 1024;
        static readonly TimeSpan RateLimitWaitMax = TimeSpan.FromSeconds(10);

#if !UNITY_EDITOR && UNITY_WEBGL
        static readonly bool InBrowser = true;
#else
        static readonly bool InBrowser = false;
#endif

        readonly string baseUrl;
        readonly string apiKey;
        readonly Func<TimeSpan, CancellationToken, Awaitable> wait;
        readonly Func<double> realtime;
        readonly IReadOnlyDictionary<string, string> headers;

        /// <param name="realtime">Seconds on a clock that only moves forward.</param>
        public ApiClient(
            string apiKey,
            string baseUrl = null,
            Func<TimeSpan, CancellationToken, Awaitable> wait = null,
            Func<double> realtime = null)
            : this(apiKey, (baseUrl ?? DefaultUrl(ProductionUrl)).TrimEnd('/'), wait ?? WaitRealtimeAsync,
                realtime ?? (() => Time.realtimeSinceStartupAsDouble), new Dictionary<string, string>())
        {
        }

        ApiClient(
            string apiKey,
            string baseUrl,
            Func<TimeSpan, CancellationToken, Awaitable> wait,
            Func<double> realtime,
            IReadOnlyDictionary<string, string> headers)
        {
            this.apiKey = apiKey;
            this.baseUrl = baseUrl;
            this.wait = wait;
            this.realtime = realtime;
            this.headers = headers;
        }

        public double Realtime => realtime();

        /// <summary>Whether a download can resume where it stopped. In the browser a Range header needs a preflight.</summary>
        public static bool CanResume => !InBrowser;

        // In the browser, a download, ours or another library's, carries the key in the
        // query: the browser then sends no preflight, and doesn't carry the key through a redirect
        // to the stored file.
        static bool KeyInQuery(bool download) => InBrowser && download;

        internal static string DefaultUrl(string productionUrl)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            var url = Environment.GetEnvironmentVariable("TOABA_API_URL");
            if (!string.IsNullOrWhiteSpace(url))
                return url;
#endif
            return productionUrl;
        }

        /// <summary>A copy that sends <paramref name="headers"/> with every request.</summary>
        public ApiClient WithHeaders(IReadOnlyDictionary<string, string> headers) =>
            new ApiClient(apiKey, baseUrl, wait, realtime, headers);

        public Awaitable<ApiResponse> SendAsync(
            string method,
            string path,
            object body = null,
            string accessToken = null,
            CancellationToken cancellation = default,
            RequestOptions extra = null) =>
            SendBytesAsync(
                method,
                path,
                body == null ? null : Encoding.UTF8.GetBytes(Json.Serialize(body)),
                "application/json",
                accessToken,
                cancellation,
                extra);

        /// <summary>Posts <paramref name="form"/> as application/x-www-form-urlencoded, as OAuth asks.</summary>
        public Awaitable<ApiResponse> PostFormAsync(
            string path, IEnumerable<(string Name, string Value)> form, CancellationToken cancellation = default) =>
            SendBytesAsync(
                "POST",
                path,
                Encoding.UTF8.GetBytes(QueryString(form)),
                "application/x-www-form-urlencoded",
                null,
                cancellation,
                null);

        /// <summary>Sends <paramref name="content"/> as it is, such as a zip, or nothing when it is null.</summary>
        public async Awaitable<ApiResponse> SendBytesAsync(
            string method,
            string path,
            byte[] content,
            string contentType,
            string accessToken,
            CancellationToken cancellation,
            RequestOptions extra)
        {
            for (var waits = 0; ; waits++)
            {
                cancellation.ThrowIfCancellationRequested();
                using var web = Request(method, path, content, contentType, accessToken);
                if (extra?.TimeoutSeconds is { } timeout)
                    web.timeout = timeout;
                if (extra?.IfNoneMatch != null)
                    web.SetRequestHeader("If-None-Match", extra.IfNoneMatch);
                if (extra?.Headers != null)
                    foreach (var header in extra.Headers)
                        web.SetRequestHeader(header.Key, header.Value);
                var sent = realtime();
                using (cancellation.Register(web.Abort))
                    await web.SendWebRequest();
                cancellation.ThrowIfCancellationRequested();

                if (web.result == UnityWebRequest.Result.ConnectionError
                    || web.result == UnityWebRequest.Result.DataProcessingError)
                    throw new ToabaException(ErrorCodes.NetworkError, $"Couldn't reach Toaba: {web.error}");
                var status = (int)web.responseCode;
                extra?.Answered?.Invoke(web.GetResponseHeader);
                if (status >= 200 && status < 300 || status == 304 && extra?.IfNoneMatch != null)
                    return new ApiResponse(
                        status, web.downloadHandler.text, sent, realtime(), web.GetResponseHeader("ETag"));

                var error = ReadError(web, web.downloadHandler.text);
                // A rate-limited request wasn't processed, so it's safe to send again.
                if (status == 429 && error.RetryAfter <= RateLimitWaitMax && waits < RateLimitWaits)
                    await wait(error.RetryAfter.Value, cancellation);
                else
                    throw error;
            }
        }

        public async Awaitable<T> SendAsync<T>(
            string method,
            string path,
            object body = null,
            string accessToken = null,
            CancellationToken cancellation = default) =>
            (await SendAsync(method, path, body, accessToken, cancellation)).Data<T>();

        /// <summary>
        /// Downloads <paramref name="path"/> onto the end of <paramref name="file"/>, asking only for the
        /// bytes after those the file has. <paramref name="progress"/> gets the file's length as it
        /// grows. A download that stops part-way keeps what arrived. With <paramref name="accessToken"/>,
        /// the redirect is followed without it.
        /// </summary>
        public async Awaitable DownloadAsync(
            string path, string file, Action<long> progress, string accessToken, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            var offset = File.Exists(file) ? new FileInfo(file).Length : 0;
            using var web = accessToken == null
                ? Request("GET", path, null, null, null, new DownloadHandlerFile(file, true))
                : new UnityWebRequest(
                    await RedirectAsync(path, accessToken, cancellation), "GET", new DownloadHandlerFile(file, true), null);
            // Unity's timeout is for the whole request, so a stalled download is timed here.
            web.timeout = 0;
            if (offset > 0)
                web.SetRequestHeader("Range", $"bytes={offset}-");
            var sending = web.SendWebRequest();
            var received = 0UL;
            var heard = realtime();
            using (cancellation.Register(web.Abort))
                while (!sending.isDone)
                {
                    await Awaitable.NextFrameAsync();
                    if (web.downloadedBytes != received)
                    {
                        received = web.downloadedBytes;
                        heard = realtime();
                        progress(offset + (long)received);
                    }
                    else if (realtime() - heard > TimeoutSeconds)
                        web.Abort();
                }
            web.downloadHandler.Dispose(); // closes the file

            var status = (int)web.responseCode;
            var expected = offset > 0 ? 206 : 200;
            string answer = null;
            // Any other answer isn't the file's bytes, but it was written to the file.
            if (status != 0 && status != expected)
                answer = CutEnd(file, offset);
            cancellation.ThrowIfCancellationRequested();
            if (status == expected && web.result == UnityWebRequest.Result.Success)
                return;
            if (status == expected && web.result == UnityWebRequest.Result.DataProcessingError)
                throw new IOException($"Couldn't write {file}: {web.error}");
            if (answer == null)
                throw new ToabaException(ErrorCodes.NetworkError, $"Couldn't reach Toaba: {web.error}");
            if (offset > 0 && (status == 200 || status == 416))
                throw new ToabaException(
                    ErrorCodes.UnexpectedResponse, $"The download of {path} couldn't resume ({status}).", status);
            throw ReadError(web, answer);
        }

        // Where the path redirects to. Object storage may refuse a request that carries a second
        // credential besides the signature in a signed URL, so the token isn't sent there.
        async Awaitable<string> RedirectAsync(string path, string accessToken, CancellationToken cancellation)
        {
            using var web = Request("GET", path, null, null, accessToken);
            web.redirectLimit = 0;
            using (cancellation.Register(web.Abort))
                await web.SendWebRequest();
            cancellation.ThrowIfCancellationRequested();
            var status = (int)web.responseCode;
            var location = web.GetResponseHeader("Location");
            if (status >= 300 && status < 400 && !string.IsNullOrEmpty(location))
                return location.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || location.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                        ? location
                        : new Uri(new Uri(web.url), location).AbsoluteUri;
            if (status == 0)
                throw new ToabaException(ErrorCodes.NetworkError, $"Couldn't reach Toaba: {web.error}");
            throw ReadError(web, web.downloadHandler.text);
        }

        public Awaitable WaitAsync(TimeSpan duration, CancellationToken cancellation) => wait(duration, cancellation);

        /// <summary>Waits for the task, but no longer than <paramref name="longest"/>. The task goes on, and its failure isn't thrown.</summary>
        public async Task WaitAtMostAsync(Task task, TimeSpan longest)
        {
            async Task Waited() => await wait(longest, CancellationToken.None);

            await Task.WhenAny(task, Waited());
        }

        public string Url(string path) => baseUrl + path;

        /// <summary>Adds the key to a request another library sends to this API. Other requests are left alone.</summary>
        public void AddKey(UnityWebRequest web)
        {
            if (!web.url.StartsWith(baseUrl + "/", StringComparison.Ordinal))
                return;
            if (KeyInQuery(download: true))
                web.url += (web.url.Contains("?") ? "&" : "?") + QueryString(new[] { ("apikey", apiKey) });
            else
                web.SetRequestHeader("apikey", apiKey);
        }

        // A page the browser opens can't send headers, so the key goes in the query.
        public string BrowserUrl(string path, IEnumerable<(string Name, string Value)> query) =>
            baseUrl + path + "?" + QueryString(new[] { ("apikey", apiKey) }.Concat(query));

        public static string QueryString(IEnumerable<(string Name, string Value)> query) =>
            string.Join("&", query.Select(pair => Uri.EscapeDataString(pair.Name) + "=" + Uri.EscapeDataString(pair.Value)));

        /// <summary>The query parameters of a URL or request target; a missing one reads as null.</summary>
        public static NameValueCollection ParseQuery(string url)
        {
            var start = url.IndexOf('?');
            return HttpUtility.ParseQueryString(start < 0 ? "" : url.Substring(start + 1));
        }

        // UnityWebRequest because HttpClient doesn't work on WebGL.
        UnityWebRequest Request(
            string method, string path, byte[] content, string contentType, string accessToken, DownloadHandler download = null)
        {
            var upload = content == null ? null : new UploadHandlerRaw(content);
            var keyInQuery = KeyInQuery(download: download != null);
            var url = keyInQuery ? BrowserUrl(path, Array.Empty<(string, string)>()) : baseUrl + path;
            var web = new UnityWebRequest(url, method, download ?? new DownloadHandlerBuffer(), upload);
            web.timeout = TimeoutSeconds;
            foreach (var header in headers)
                web.SetRequestHeader(header.Key, header.Value);
            if (!keyInQuery && apiKey != null)
                web.SetRequestHeader("apikey", apiKey);
            if (download == null)
                web.SetRequestHeader("Accept", "application/json");
            if (content != null)
                web.SetRequestHeader("Content-Type", contentType);
            if (accessToken != null)
                web.SetRequestHeader("Authorization", "Bearer " + accessToken);
            return web;
        }

        // {"error": code, "message": text, "errors": {field: [text]}}; content errors and the errors of
        // the endpoint itself have only the code.
        static ToabaException ReadError(UnityWebRequest web, string text)
        {
            var status = (int)web.responseCode;
            TimeSpan? retryAfter = null;
            if (int.TryParse(web.GetResponseHeader("retry-after"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds))
                retryAfter = TimeSpan.FromSeconds(seconds);

            var body = Json.TryParseObject(text);
            var errors = body?["errors"] as JObject;
            var code = Json.Text(body?["error"]) ?? (status == 429 ? ErrorCodes.RateLimited : ErrorCodes.UnexpectedResponse);
            var message = Json.Text(body?["message"]) ?? $"Toaba answered {status}: {code}";
            return new ToabaException(
                code, message, status, FieldErrors(errors), retryAfter, web.GetResponseHeader("x-request-id"), body);
        }

        static Dictionary<string, IReadOnlyList<string>> FieldErrors(JObject errors)
        {
            var fields = new Dictionary<string, IReadOnlyList<string>>();
            if (errors == null)
                return fields;
            foreach (var field in errors.Properties())
                if (field.Value is JArray messages)
                    fields[field.Name] = messages.Select(Json.Text).Where(message => message != null).ToArray();
            return fields;
        }

        // Removes what was written to the file after offset and returns the start of it as text.
        static string CutEnd(string file, long offset)
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite);
            stream.Position = offset;
            var end = new byte[Math.Min(stream.Length - offset, ErrorBytesMax)];
            var read = stream.Read(end, 0, end.Length);
            stream.SetLength(offset);
            return Encoding.UTF8.GetString(end, 0, read);
        }

        // Real time, so Time.timeScale = 0 doesn't stall it.
        static async Awaitable WaitRealtimeAsync(TimeSpan duration, CancellationToken cancellation)
        {
            var end = Time.realtimeSinceStartupAsDouble + duration.TotalSeconds;
            while (Time.realtimeSinceStartupAsDouble < end)
                await Awaitable.NextFrameAsync(cancellation);
        }
    }

    /// <summary>What one kind of request adds to the usual: headers, and a look at each answer's headers.</summary>
    internal sealed class RequestOptions
    {
        public IReadOnlyDictionary<string, string> Headers;

        /// <summary>An ETag the answer may match, which makes a 304 an answer.</summary>
        public string IfNoneMatch;

        public Action<Func<string, string>> Answered;

        /// <summary>For the whole request, in place of the usual 30 seconds.</summary>
        public int? TimeoutSeconds;
    }

    internal sealed class ApiResponse
    {
        readonly string body;

        public int Status { get; }

        /// <summary>When the answered attempt was sent and its answer arrived, in <see cref="ApiClient.Realtime"/> seconds.</summary>
        public double Sent { get; }

        public double Received { get; }

        public string ETag { get; }

        public ApiResponse(int status, string body, double sent, double received, string etag)
        {
            Status = status;
            this.body = body;
            Sent = sent;
            Received = received;
            ETag = etag;
        }

        public T Data<T>() => Body<Envelope<T>>() is { } envelope ? envelope.Data : throw Unreadable();

        /// <summary>The body as <typeparamref name="T"/>, for answers without a data envelope.</summary>
        public T Body<T>()
        {
            try
            {
                return Json.Deserialize<T>(body);
            }
            catch (JsonException)
            {
                throw Unreadable();
            }
        }

        /// <summary>The body as it came for <c>string</c>, and read as <typeparamref name="T"/> otherwise.</summary>
        public T TextOrBody<T>() => typeof(T) == typeof(string) ? (T)(object)body : Body<T>();

        ToabaException Unreadable() =>
            new ToabaException(ErrorCodes.UnexpectedResponse, $"Couldn't read Toaba's answer ({Status})", Status);

        [Preserve]
        sealed class Envelope<T>
        {
            [JsonProperty(Required = Required.AllowNull)]
            public T Data;
        }
    }
}
