// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The engine's HTTP on Windows.Web.Http: on the phone, System.Net.Http's handler refuses to run
// without its own cookie handling, and the bundle must own every Cookie and Set-Cookie header.
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Web.Http;
using Windows.Web.Http.Filters;
using YMusic.Core.Host;

namespace YMusic.W10M.Services
{
    public sealed class WinRtHttpBackend : IHttpBackend
    {
        private static readonly HashSet<string> ContentHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Type", "Content-Encoding", "Content-Language", "Content-Location",
            "Content-Disposition", "Content-Range", "Content-MD5", "Expires", "Last-Modified",
        };
        // Set by the stack itself.
        private static readonly HashSet<string> Skipped = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Length", "Host", "Connection", "Transfer-Encoding",
        };
        // The header map joins repeated Set-Cookie headers with commas; a new cookie starts at "name=".
        private static readonly Regex CookieSplit = new Regex(@",(?=\s*[A-Za-z0-9_!#$%&'*+.^`|~-]+=)");

        private volatile HttpClient following = Build(true);
        private volatile HttpClient notFollowing = Build(false);
        private long renewedAt;

        // A send that dies at once is a kept-open connection the phone dropped while it slept: with the screen off
        // every connection goes stale between songs. The stack does not retry a POST on a dead connection by itself,
        // and each try only discards one of them, so the next song could not start until the phone was woken.
        private const int Retries = 8;
        private const int DeadWithinMs = 1500;

        private void Renew()
        {
            long now = Environment.TickCount;
            lock (ContentHeaders)
            {
                if (renewedAt != 0 && now - renewedAt < 5000) return;
                renewedAt = now;
                // The old clients are left to finish the answers still being read from them.
                following = Build(true);
                notFollowing = Build(false);
            }
        }

        public async Task<HttpAnswer> SendAsync(HttpSpec spec, CancellationToken cancel)
        {
            for (int attempt = 0; ; attempt++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                try { return await SendOnceAsync(spec, cancel).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
                catch (Exception error) when (attempt < Retries && clock.ElapsedMilliseconds < DeadWithinMs && !cancel.IsCancellationRequested)
                {
                    AppLog.Info("http", "send died at once (0x" + error.HResult.ToString("x8") + "), try " + (attempt + 2) + ": " + spec.Url.Host);
                    // After a few dead connections in a row, start over with a fresh set.
                    if (attempt >= 2) Renew();
                }
                await Task.Delay(attempt < 2 ? 40 : 400, cancel).ConfigureAwait(false);
            }
        }

        private static HttpClient Build(bool follow)
        {
            var filter = new HttpBaseProtocolFilter
            {
                AllowAutoRedirect = follow,
                AutomaticDecompression = true,
                AllowUI = false,
                CookieUsageBehavior = HttpCookieUsageBehavior.NoCookies,
            };
            filter.CacheControl.ReadBehavior = HttpCacheReadBehavior.NoCache;
            filter.CacheControl.WriteBehavior = HttpCacheWriteBehavior.NoCache;
            return new HttpClient(filter);
        }

        private async Task<HttpAnswer> SendOnceAsync(HttpSpec spec, CancellationToken cancel)
        {
            var request = new HttpRequestMessage(new HttpMethod(spec.Method), spec.Url);
            if (spec.Body != null) request.Content = new HttpBufferContent(spec.Body.AsBuffer());
            foreach (var header in spec.Headers)
            {
                if (Skipped.Contains(header.Key)) continue;
                if (ContentHeaders.Contains(header.Key))
                {
                    if (request.Content == null) continue;
                    request.Content.Headers.Remove(header.Key);
                    request.Content.Headers.TryAppendWithoutValidation(header.Key, header.Value);
                }
                else
                {
                    request.Headers.Remove(header.Key);
                    request.Headers.TryAppendWithoutValidation(header.Key, header.Value);
                }
            }
            var client = spec.FollowRedirects ? following : notFollowing;
            var response = await client.SendRequestAsync(request, HttpCompletionOption.ResponseHeadersRead).AsTask(cancel).ConfigureAwait(false);
            var answer = new HttpAnswer
            {
                Status = (int)response.StatusCode,
                Message = response.ReasonPhrase ?? "",
                FinalUrl = (response.RequestMessage != null && response.RequestMessage.RequestUri != null
                    ? response.RequestMessage.RequestUri : spec.Url).AbsoluteUri,
                Owner = response,
            };
            foreach (var header in response.Headers) Add(answer, header.Key, header.Value);
            if (response.Content != null)
            {
                foreach (var header in response.Content.Headers)
                {
                    // The body arrives decoded, so its encoding and encoded length no longer describe it.
                    if (string.Equals(header.Key, "Content-Encoding", StringComparison.OrdinalIgnoreCase)) continue;
                    Add(answer, header.Key, header.Value);
                }
                var input = await response.Content.ReadAsInputStreamAsync().AsTask(cancel).ConfigureAwait(false);
                answer.Body = input.AsStreamForRead();
            }
            return answer;
        }

        private static void Add(HttpAnswer answer, string name, string value)
        {
            if (string.Equals(name, "Set-Cookie", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var cookie in CookieSplit.Split(value))
                {
                    string trimmed = cookie.Trim();
                    if (trimmed.Length > 0) answer.Headers.Add(new KeyValuePair<string, string>(name, trimmed));
                }
                return;
            }
            answer.Headers.Add(new KeyValuePair<string, string>(name, value));
        }
    }
}
