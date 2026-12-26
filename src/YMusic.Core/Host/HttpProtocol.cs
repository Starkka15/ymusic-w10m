// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The "http" host protocol (quickjs/HOST_PROTOCOLS.md section 1): one control pipe per exchange,
// an optional body pipe, JSON heads, EOF-delimited raw bodies.
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;

namespace YMusic.Core.Host
{
    /// <summary>Lets the app answer some requests itself (the media proxy seam).</summary>
    public interface IHttpInterceptor
    {
        /// <summary>Null = not handled; the request goes to the network.</summary>
        Task<HttpAnswer> TryServeAsync(HttpSpec spec, string mediaTag, IHttpBackend network, CancellationToken cancel);
    }

    internal static class HttpProtocol
    {
        private const string SabrFormatsHeader = "X-Ym-Af";
        private const int DefaultTimeoutMs = 10000;
        private const int BodyChunk = 32 * 1024;

        public static void Install(JsRuntime runtime, IHttpBackend backend, IHttpInterceptor interceptor, HostLog log)
        {
            runtime.OnAccept("http", pipe => ServeAsync(runtime, pipe, backend, interceptor, log));
        }

        private static async Task ServeAsync(JsRuntime runtime, Pipe pipe, IHttpBackend backend,
            IHttpInterceptor interceptor, HostLog log)
        {
            var reader = new JsonPipeReader(pipe);
            JObject head;
            try
            {
                head = await reader.ReadHeadAsync().ConfigureAwait(false);
            }
            catch (PipeResetException)
            {
                await Finish(pipe).ConfigureAwait(false);
                return;
            }
            catch (HeadException error)
            {
                await Reject(pipe, log, "invalid request: " + error.Message).ConfigureAwait(false);
                return;
            }
            if (reader.Trailing.Length != 0) throw new PipeException("W20002 unexpected data on the control pipe");

            HttpSpec spec;
            string bodyCommand, mediaTag;
            int timeoutMs;
            try
            {
                spec = Prepare(head, out bodyCommand, out timeoutMs, out mediaTag);
            }
            catch (Exception error)
            {
                await Reject(pipe, log, "invalid request: " + error.Message).ConfigureAwait(false);
                return;
            }

            using (var cancel = new CancellationTokenSource())
            {
                // The request direction carries nothing after the head: END = the client is done
                // with the response, RESET = cancel. Either is observable at every stage.
                var watcher = WatchAsync(pipe);
                var exchange = ExchangeAsync(runtime, pipe, spec, bodyCommand, timeoutMs, mediaTag, backend, interceptor, log, cancel.Token);
                var first = await Task.WhenAny(watcher, exchange).ConfigureAwait(false);
                if (first == watcher)
                {
                    var seen = await watcher.ConfigureAwait(false);
                    if (seen == Watch.Data) throw new PipeException("W20002 unexpected data on the control pipe");
                    if (seen == Watch.Cancelled)
                    {
                        cancel.Cancel();
                        try { await exchange.ConfigureAwait(false); } catch (Exception) { }
                        await Finish(pipe).ConfigureAwait(false);
                        return;
                    }
                }
                await exchange.ConfigureAwait(false);
            }
            await Finish(pipe).ConfigureAwait(false);
        }

        private enum Watch { Ended, Cancelled, Data }

        private static async Task<Watch> WatchAsync(Pipe pipe)
        {
            try
            {
                var chunk = await pipe.ReceiveAsync(1).ConfigureAwait(false);
                return chunk == null ? Watch.Ended : Watch.Data;
            }
            catch (PipeException)
            {
                return Watch.Cancelled;
            }
        }

        private static async Task Finish(Pipe pipe)
        {
            await pipe.CloseWriteAsync(null).ConfigureAwait(false);
            await pipe.CloseReadAsync().ConfigureAwait(false);
        }

        private static Task Reject(Pipe pipe, HostLog log, string message)
        {
            log.Warn("http", "W20001 " + message);
            return Reset(pipe, "W20001", message);
        }

        private static async Task Reset(Pipe pipe, string code, string message)
        {
            await pipe.CloseWriteAsync(new WireError(code, message).ToReason()).ConfigureAwait(false);
            await pipe.CloseReadAsync().ConfigureAwait(false);
        }

        private static HttpSpec Prepare(JObject head, out string bodyCommand, out int timeoutMs, out string mediaTag)
        {
            var spec = new HttpSpec();
            mediaTag = null;
            spec.Method = (string)head["method"] ?? "GET";
            var headers = head["headers"] as JArray;
            if (headers != null)
            {
                foreach (var pair in headers)
                {
                    var entry = pair as JArray;
                    if (entry == null || entry.Count < 2) throw new FormatException("header entry without a name or value");
                    string name = (string)entry[0], value = (string)entry[1];
                    if (string.IsNullOrEmpty(name) || value == null) throw new FormatException("header entry without a name or value");
                    if (string.Equals(name, SabrFormatsHeader, StringComparison.OrdinalIgnoreCase))
                    {
                        mediaTag = value;
                        continue;
                    }
                    spec.Headers.Add(new KeyValuePair<string, string>(name, value));
                }
            }
            var opts = head["opts"] as JObject;
            var follow = opts != null ? opts["followRedirects"] : null;
            spec.FollowRedirects = follow == null || follow.Type != JTokenType.Boolean || (bool)follow;
            var timeout = opts != null ? opts["timeoutMs"] : null;
            timeoutMs = timeout != null && (timeout.Type == JTokenType.Integer || timeout.Type == JTokenType.Float)
                ? (int)Math.Min(int.MaxValue, Math.Max(1, (double)timeout)) : DefaultTimeoutMs;
            Uri url;
            if (!Uri.TryCreate((string)head["url"] ?? "", UriKind.Absolute, out url)) throw new FormatException("bad URL");
            if (url.Scheme != "http" && url.Scheme != "https") throw new FormatException("URL scheme is not allowed: " + url.Scheme);
            spec.Url = url;
            bodyCommand = (string)head["bodyCmd"];
            return spec;
        }

        private static async Task ExchangeAsync(JsRuntime runtime, Pipe pipe, HttpSpec spec, string bodyCommand,
            int timeoutMs, string mediaTag, IHttpBackend backend, IHttpInterceptor interceptor, HostLog log,
            CancellationToken cancel)
        {
            log.Info("http", spec.Method + " " + spec.Url.Host + spec.Url.AbsolutePath);
            HttpAnswer answer;
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                {
                    deadline.CancelAfter(timeoutMs);
                    if (bodyCommand != null) spec.Body = await ReadBodyAsync(runtime, bodyCommand).ConfigureAwait(false);
                    answer = null;
                    if (interceptor != null)
                        answer = await interceptor.TryServeAsync(spec, mediaTag, backend, deadline.Token).ConfigureAwait(false);
                    if (answer == null) answer = await backend.SendAsync(spec, deadline.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                if (cancel.IsCancellationRequested) return;
                log.Warn("http", "request failed: timeout " + spec.Url.Host + spec.Url.AbsolutePath);
                await Reset(pipe, "network", "request failed: timeout").ConfigureAwait(false);
                return;
            }
            catch (Exception error)
            {
                var message = "request failed: " + Chain(error);
                log.Warn("http", message);
                await Reset(pipe, "network", message).ConfigureAwait(false);
                return;
            }

            using (answer)
            {
                log.Info("http", "HTTP " + answer.Status + " " + spec.Url.Host + spec.Url.AbsolutePath);
                var headers = new JArray();
                foreach (var header in answer.Headers) headers.Add(new JArray(header.Key, header.Value));
                var head = new JObject
                {
                    ["status"] = answer.Status,
                    ["message"] = answer.Message,
                    ["url"] = answer.FinalUrl,
                    ["headers"] = headers,
                };
                try
                {
                    await pipe.SendAsync(head.ToString(Formatting.None)).ConfigureAwait(false);
                }
                catch (PipeBrokenException) { return; }

                if (answer.Body != null)
                {
                    var buffer = new byte[BodyChunk];
                    while (true)
                    {
                        int read;
                        try
                        {
                            read = await answer.Body.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { return; }
                        catch (Exception error)
                        {
                            if (cancel.IsCancellationRequested) return;
                            var message = "response body failed: " + Chain(error);
                            log.Warn("http", message);
                            await Reset(pipe, "network", message).ConfigureAwait(false);
                            return;
                        }
                        if (read <= 0) break;
                        try
                        {
                            await pipe.SendAsync(buffer, 0, read).ConfigureAwait(false);
                        }
                        catch (PipeBrokenException) { return; }
                    }
                }
                await pipe.CloseWriteAsync(null).ConfigureAwait(false);
            }
        }

        private static async Task<byte[]> ReadBodyAsync(JsRuntime runtime, string command)
        {
            using (var body = await runtime.OpenPipeAsync(command).ConfigureAwait(false))
            {
                var bytes = await body.ReadToEndAsync().ConfigureAwait(false);
                await body.CloseWriteAsync(null).ConfigureAwait(false);
                await body.CloseReadAsync().ConfigureAwait(false);
                return bytes;
            }
        }

        private static string Chain(Exception error)
        {
            var text = error.Message;
            for (var inner = error.InnerException; inner != null; inner = inner.InnerException) text += ": " + inner.Message;
            return text;
        }
    }
}
