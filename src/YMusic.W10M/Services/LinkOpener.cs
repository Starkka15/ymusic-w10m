// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Opens YouTube and YouTube Music links: pasted into search, shared from another app, or handed
// over through the ymusic: and vnd.youtube: link types.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YMusic.W10M.Models;
using YMusic.W10M.Views;

namespace YMusic.W10M.Services
{
    public static class LinkOpener
    {
        private static readonly Regex VideoId = new Regex("^[A-Za-z0-9_-]{11}$");
        private static readonly Regex FirstLink = new Regex(@"(https?://\S+|vnd\.youtube:\S+|ymusic:\S+)", RegexOptions.IgnoreCase);

        /// <summary>A link waiting for the main page to be ready (the app was started by it).</summary>
        public static string Pending;

        private static Dictionary<string, string> Query(string query)
        {
            var map = new Dictionary<string, string>();
            foreach (string pair in query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0) map[pair.Substring(0, eq)] = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
            }
            return map;
        }

        /// <summary>True when the text holds a YouTube link; it is then opened or played.</summary>
        public static bool TryOpen(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            var found = FirstLink.Match(text.Trim());
            if (!found.Success) return false;
            string link = found.Value.TrimEnd('.', ',', ')', '"');
            if (link.StartsWith("ymusic:", StringComparison.OrdinalIgnoreCase))
            {
                string inner;
                int q = link.IndexOf('?');
                return q > 0 && Query(link.Substring(q)).TryGetValue("u", out inner) && TryOpen(inner);
            }
            if (link.StartsWith("vnd.youtube:", StringComparison.OrdinalIgnoreCase))
            {
                string id = link.Substring(12).TrimStart('/');
                int cut = id.IndexOfAny(new[] { '?', '&' });
                if (cut > 0) id = id.Substring(0, cut);
                if (!VideoId.IsMatch(id)) return false;
                Play(id);
                return true;
            }
            Uri uri;
            if (!Uri.TryCreate(link, UriKind.Absolute, out uri)) return false;
            string host = uri.Host.ToLowerInvariant();
            if (host.StartsWith("www.")) host = host.Substring(4);
            if (host.StartsWith("m.")) host = host.Substring(2);
            string path = uri.AbsolutePath;
            var args = Query(uri.Query);
            string video = null, list;
            args.TryGetValue("list", out list);
            if (host == "youtu.be") video = path.Trim('/');
            else if (host == "youtube.com" || host == "music.youtube.com" || host == "youtube-nocookie.com")
            {
                bool music = host == "music.youtube.com";
                if (path == "/watch") args.TryGetValue("v", out video);
                else if (path.StartsWith("/shorts/") || path.StartsWith("/live/") || path.StartsWith("/embed/") || path.StartsWith("/v/")) video = path.Split('/')[2];
                else if (path == "/playlist" && !string.IsNullOrEmpty(list))
                {
                    // Albums and music playlists have their own page in YouTube Music.
                    Ui.Open(music ? "/ytmusic/browse?id=" + (list.StartsWith("VL") ? list : "VL" + list) : "/playlist?list=" + list, "Playlist");
                    return true;
                }
                else if (music && path.StartsWith("/browse/")) { Ui.Open("/ytmusic/browse?id=" + path.Substring(8).Trim('/'), ""); return true; }
                else if (music && path.StartsWith("/channel/")) { Ui.Open("/ytmusic/browse?id=" + path.Substring(9).Trim('/'), ""); return true; }
                else if (path.StartsWith("/channel/") || path.StartsWith("/@") || path.StartsWith("/c/") || path.StartsWith("/user/")) { Ui.Open(path, ""); return true; }
                else return false;
            }
            else return false;
            if (string.IsNullOrEmpty(video) || !VideoId.IsMatch(video)) return false;
            Play(video);
            return true;
        }

        private static void Play(string videoId)
        {
            var item = new FeedItem { Kind = "video", Id = videoId, Title = "YouTube video", Subtitle = "", Thumb = "https://i.ytimg.com/vi/" + videoId + "/mqdefault.jpg", ThumbLarge = "https://i.ytimg.com/vi/" + videoId + "/hqdefault.jpg" };
            var ignored = PlayNamedAsync(item);
        }

        // A bare link has no title; look it up first, but play regardless.
        private static async Task PlayNamedAsync(FeedItem item)
        {
            try
            {
                var lookup = EngineHost.Instance.FeedAsync("yt/video-details", new JObject { ["videoId"] = item.Id });
                if (await Task.WhenAny(lookup, Task.Delay(4000)) == lookup)
                {
                    var details = await lookup;
                    string title = (string)details["title"];
                    if (!string.IsNullOrEmpty(title)) item.Title = title;
                    string channel = (string)details["channelTitle"] ?? (string)details["author"] ?? (string)(details["channel"] as JObject)?["title"];
                    if (!string.IsNullOrEmpty(channel)) { item.Subtitle = channel; item.ChannelTitle = channel; }
                }
            }
            catch (Exception error) { AppLog.Warn("link", "details lookup failed: " + error.Message); }
            PlayerService.Instance.Play(new[] { item }, 0);
            AppLog.Info("link", "playing " + item.Id);
        }
    }
}
