// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace YMusic.Core.Host
{
    public sealed class HttpSpec
    {
        public string Method = "GET";
        public Uri Url;
        public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public bool FollowRedirects = true;
        /// <summary>The whole request body, or null.</summary>
        public byte[] Body;
    }

    public sealed class HttpAnswer : IDisposable
    {
        public int Status;
        public string Message = "";
        public string FinalUrl;
        public List<KeyValuePair<string, string>> Headers = new List<KeyValuePair<string, string>>();
        public Stream Body;
        public IDisposable Owner;

        public void Dispose()
        {
            if (Body != null) Body.Dispose();
            if (Owner != null) Owner.Dispose();
        }
    }

    public interface IHttpBackend
    {
        /// <summary>Completes at the response head; the body streams from <see cref="HttpAnswer.Body"/>.</summary>
        Task<HttpAnswer> SendAsync(HttpSpec spec, CancellationToken cancel);
    }

    /// <summary>
    /// System.Net.Http with no cookie jar of its own: the bundle cooks every Cookie header and
    /// stores every Set-Cookie itself. gzip is decoded here, as the other hosts' clients do.
    /// </summary>
    public sealed class NetHttpBackend : IHttpBackend
    {
        private static readonly HashSet<string> ContentHeaders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Content-Type", "Content-Length", "Content-Encoding", "Content-Language", "Content-Location",
            "Content-Disposition", "Content-Range", "Content-MD5", "Expires", "Last-Modified", "Allow",
        };

        private readonly HttpClient following;
        private readonly HttpClient notFollowing;

        public NetHttpBackend()
        {
            following = Build(true);
            notFollowing = Build(false);
        }

        private static HttpClient Build(bool follow)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = follow,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.GZip,
            };
            if (follow) handler.MaxAutomaticRedirections = 20;
            return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        }

        public async Task<HttpAnswer> SendAsync(HttpSpec spec, CancellationToken cancel)
        {
            var request = new HttpRequestMessage(new HttpMethod(spec.Method), spec.Url);
            if (spec.Body != null) request.Content = new ByteArrayContent(spec.Body);
            foreach (var header in spec.Headers)
            {
                if (ContentHeaders.Contains(header.Key))
                {
                    if (request.Content == null) request.Content = new ByteArrayContent(new byte[0]);
                    request.Content.Headers.Remove(header.Key);
                    request.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
                else
                {
                    request.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
            var client = spec.FollowRedirects ? following : notFollowing;
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel).ConfigureAwait(false);
            var answer = new HttpAnswer
            {
                Status = (int)response.StatusCode,
                Message = response.ReasonPhrase ?? "",
                FinalUrl = (response.RequestMessage != null && response.RequestMessage.RequestUri != null
                    ? response.RequestMessage.RequestUri : spec.Url).AbsoluteUri,
                Owner = response,
            };
            foreach (var header in response.Headers)
            {
                foreach (var value in header.Value) answer.Headers.Add(new KeyValuePair<string, string>(header.Key, value));
            }
            if (response.Content != null)
            {
                foreach (var header in response.Content.Headers)
                {
                    foreach (var value in header.Value) answer.Headers.Add(new KeyValuePair<string, string>(header.Key, value));
                }
                answer.Body = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            }
            return answer;
        }
    }
}
