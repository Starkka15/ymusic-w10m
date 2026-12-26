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

        private readonly HttpClient following = Build(true);
        private readonly HttpClient notFollowing = Build(false);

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

        public async Task<HttpAnswer> SendAsync(HttpSpec spec, CancellationToken cancel)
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
