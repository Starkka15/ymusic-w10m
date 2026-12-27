// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Skippable segments (sponsor reads, intros, non-music parts). Upstream asks its own server; this asks
// the public SponsorBlock service with a hash prefix, so the video id itself is never sent.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Security.Cryptography;
using Windows.Security.Cryptography.Core;
using Windows.Web.Http;

namespace YMusic.W10M.Services
{
    public struct SkipSegment
    {
        public double Start, End;
    }

    public static class SponsorBlock
    {
        private const string Categories = "%5B%22sponsor%22%2C%22selfpromo%22%2C%22interaction%22%2C%22intro%22%2C%22outro%22%2C%22music_offtopic%22%5D";
        private static readonly Dictionary<string, KeyValuePair<DateTime, List<SkipSegment>>> cache = new Dictionary<string, KeyValuePair<DateTime, List<SkipSegment>>>();
        private static readonly HttpClient client = new HttpClient();

        public static async Task<List<SkipSegment>> SegmentsAsync(string videoId)
        {
            KeyValuePair<DateTime, List<SkipSegment>> hit;
            lock (cache)
                if (cache.TryGetValue(videoId, out hit) && DateTime.UtcNow - hit.Key < TimeSpan.FromMinutes(6)) return hit.Value;
            var result = new List<SkipSegment>();
            try
            {
                var hash = HashAlgorithmProvider.OpenAlgorithm(HashAlgorithmNames.Sha256)
                    .HashData(CryptographicBuffer.ConvertStringToBinary(videoId, BinaryStringEncoding.Utf8));
                string prefix = CryptographicBuffer.EncodeToHexString(hash).Substring(0, 4);
                var response = await client.GetAsync(new Uri("https://sponsor.ajay.app/api/skipSegments/" + prefix + "?categories=" + Categories));
                if (response.IsSuccessStatusCode)
                {
                    var videos = JToken.Parse(await response.Content.ReadAsStringAsync()) as JArray ?? new JArray();
                    foreach (var video in videos)
                    {
                        if ((string)video["videoID"] != videoId) continue;
                        foreach (var segment in video["segments"] as JArray ?? new JArray())
                        {
                            var pair = segment["segment"] as JArray;
                            if (pair == null || pair.Count < 2 || (string)segment["actionType"] == "mute") continue;
                            double start = (double)pair[0], end = (double)pair[1];
                            if (end - start >= 1) result.Add(new SkipSegment { Start = start, End = end });
                        }
                    }
                }
            }
            catch (Exception error)
            {
                AppLog.Warn("sponsorblock", "lookup failed: " + error.Message);
                lock (cache) if (cache.TryGetValue(videoId, out hit)) return hit.Value;   // a stale answer beats none
                return result;
            }
            result = result.OrderBy(segment => segment.Start).ToList();
            lock (cache) cache[videoId] = new KeyValuePair<DateTime, List<SkipSegment>>(DateTime.UtcNow, result);
            return result;
        }
    }
}
