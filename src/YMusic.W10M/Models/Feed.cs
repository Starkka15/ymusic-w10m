// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// View models over the engine's YtFeedPage JSON (sections of items).
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace YMusic.W10M.Models
{
    public sealed class FeedItem
    {
        public string Kind { get; set; }
        public string Id { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Url { get; set; }
        public string Thumb { get; set; }
        public string ThumbLarge { get; set; }
        public string Duration { get; set; }
        public bool Round { get; set; }
        public string ChannelUrl { get; set; }
        public string ChannelTitle { get; set; }
        public long DurationMs { get; set; }
        public bool Live { get; set; }
        /// <summary>Set on rows of a playlist the signed-in user can edit.</summary>
        public string RemoveToken { get; set; }
        /// <summary>A file on this phone (a download) to play in place of the stream.</summary>
        public string LocalPath { get; set; }
        /// <summary>The album of a song from the phone's own library.</summary>
        public string Album { get; set; }
        /// <summary>A file with no YouTube id: it has no stream, radio, link or online actions.</summary>
        public bool LocalOnly { get { return !string.IsNullOrEmpty(Id) && Id[0] == '@'; } }

        public bool Playable { get { return Kind == "video" && !string.IsNullOrEmpty(Id); } }
        /// <summary>Square art corners: round for artists and channels.</summary>
        public Windows.UI.Xaml.CornerRadius Corner { get { return new Windows.UI.Xaml.CornerRadius(Round ? 200 : 4); } }

        /// <summary>The link people share for this item (upstream's own share host).</summary>
        public string ShareLink
        {
            get
            {
                if (LocalOnly) return "";
                if (Kind == "video") return "https://www.youtube.com/watch?v=" + Id;
                if (!string.IsNullOrEmpty(Url) && Url.StartsWith("/ytmusic/browse?id=")) return "https://music.youtube.com/browse/" + Url.Substring(19);
                if (!string.IsNullOrEmpty(Url) && Url.StartsWith("/")) return "https://www.youtube.com" + Url;
                return Url ?? "";
            }
        }

        /// <summary>The fields a saved queue or history row needs to come back through <see cref="From"/>.</summary>
        public JObject ToJson()
        {
            var o = new JObject { ["kind"] = Kind, ["id"] = Id, ["title"] = Title, ["subtitleLine1"] = Subtitle, ["duration"] = Duration, ["durationMs"] = DurationMs };
            if (!string.IsNullOrEmpty(Url)) o["url"] = Url;
            if (!string.IsNullOrEmpty(ChannelUrl)) o["channelUrl"] = ChannelUrl;
            if (!string.IsNullOrEmpty(ChannelTitle)) o["channelTitle"] = ChannelTitle;
            if (Live) o["live"] = true;
            if (!string.IsNullOrEmpty(LocalPath)) o["localPath"] = LocalPath;
            if (!string.IsNullOrEmpty(Album)) o["album"] = Album;
            var thumbs = new JArray();
            if (!string.IsNullOrEmpty(Thumb)) thumbs.Add(new JObject { ["url"] = Thumb, ["w"] = 200 });
            if (!string.IsNullOrEmpty(ThumbLarge) && ThumbLarge != Thumb) thumbs.Add(new JObject { ["url"] = ThumbLarge, ["w"] = 800 });
            o["thumbs"] = thumbs;
            return o;
        }

        public static FeedItem From(JToken raw)
        {
            if (raw == null || raw.Type != JTokenType.Object) return null;
            string kind = (string)raw["kind"];
            string title = (string)raw["title"];
            if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(title) || kind == "tag") return null;
            string line1 = (string)raw["subtitleLine1"];
            string line2 = (string)raw["subtitleLine2"];
            string subtitle = string.IsNullOrEmpty(line1) ? (string)raw["channelTitle"] : line1;
            if (kind != "video" && !string.IsNullOrEmpty(line2) && string.IsNullOrEmpty(subtitle)) subtitle = line2;
            var item = new FeedItem
            {
                Kind = kind,
                Id = (string)raw["id"],
                Title = title,
                Subtitle = subtitle ?? "",
                Url = (string)raw["url"],
                Duration = (string)raw["duration"] ?? "",
                Round = kind == "channel",
                ChannelUrl = (string)raw["channelUrl"],
                ChannelTitle = (string)raw["channelTitle"],
                DurationMs = (long?)raw["durationMs"] ?? 0,
                Live = (bool?)raw["live"] ?? false,
                RemoveToken = (string)raw["removeToken"],
                LocalPath = (string)raw["localPath"],
                Album = (string)raw["album"],
            };
            PickThumbs(raw["thumbs"] as JArray, item);
            return item;
        }

        // The smallest picture that still fills a list row, and the largest for the player page.
        private static void PickThumbs(JArray thumbs, FeedItem item)
        {
            if (thumbs == null) return;
            int smallWidth = int.MaxValue, largeWidth = -1;
            foreach (var thumb in thumbs)
            {
                string url = (string)thumb["url"];
                if (string.IsNullOrEmpty(url)) continue;
                if (url.StartsWith("//")) url = "https:" + url;
                int width = (int?)thumb["w"] ?? 0;
                if (width >= 200 && width < smallWidth) { smallWidth = width; item.Thumb = url; }
                if (width > largeWidth) { largeWidth = width; item.ThumbLarge = url; }
            }
            if (item.Thumb == null) item.Thumb = item.ThumbLarge;
        }
    }

    public sealed class FeedSection
    {
        public string Title { get; set; }
        /// <summary>"grid" and "carousel" sections scroll sideways as cards; everything else is a list.</summary>
        public bool Cards { get; set; }
        /// <summary>Where the section's "see all" leads, when it has one.</summary>
        public string MoreUrl { get; set; }
        public string MoreText { get; set; }
        public List<FeedItem> Items { get; } = new List<FeedItem>();
    }

    public sealed class FeedChip
    {
        public string Title { get; set; }
        public string Token { get; set; }
    }

    public sealed class FeedTab
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public string Params { get; set; }
        public bool Selected { get; set; }
    }

    public sealed class FeedPage
    {
        public List<FeedSection> Sections { get; } = new List<FeedSection>();
        public List<FeedChip> Chips { get; } = new List<FeedChip>();
        public List<FeedTab> Tabs { get; } = new List<FeedTab>();
        public string Continuation { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        /// <summary>Channel pages: the channel, and whether the signed-in user follows it (null when unknown).</summary>
        public string ChannelId { get; set; }
        public bool? Subscribed { get; set; }
        /// <summary>Playlist pages that can be kept in the user's library.</summary>
        public string SavePlaylistId { get; set; }
        public bool? Saved { get; set; }
        public string EmptyMessage { get; set; }

        public static FeedPage From(JToken raw)
        {
            var page = new FeedPage();
            if (raw == null || raw.Type != JTokenType.Object) return page;
            page.Continuation = (string)raw["continuation"];
            page.EmptyMessage = (string)raw["emptyMessage"] ?? (string)raw["emptyTitle"];
            var header = raw["pageHeader"] as JObject;
            if (header != null)
            {
                page.Title = (string)header["title"];
                page.Subtitle = (string)header["subtitleLine1"];
                page.ChannelId = (string)header["channelId"];
                page.Subscribed = (bool?)header["subscribed"];
                page.SavePlaylistId = (string)header["savePlaylistId"];
                page.Saved = (bool?)header["saved"];
            }
            foreach (var rawSection in raw["sections"] as JArray ?? new JArray())
            {
                string layout = (string)rawSection["layout"];
                var section = new FeedSection { Cards = layout == "grid" || layout == "carousel" };
                var sectionHeader = rawSection["header"] as JObject;
                if (sectionHeader != null)
                {
                    section.Title = (string)sectionHeader["title"];
                    section.MoreUrl = (string)sectionHeader["ctaDeeplink"];
                    section.MoreText = (string)sectionHeader["ctaText"];
                }
                foreach (var rawItem in rawSection["items"] as JArray ?? new JArray())
                {
                    var item = FeedItem.From(rawItem);
                    if (item != null) section.Items.Add(item);
                }
                if (page.Continuation == null) page.Continuation = (string)rawSection["continuation"];
                if (section.Items.Count > 0) page.Sections.Add(section);
            }
            foreach (var chip in raw["chips"] as JArray ?? new JArray())
            {
                string title = (string)chip["title"], token = (string)chip["token"];
                if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(token)) page.Chips.Add(new FeedChip { Title = title, Token = token });
            }
            foreach (var tab in raw["pageTabs"] as JArray ?? new JArray())
            {
                string title = (string)tab["title"], url = (string)tab["url"];
                if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(url))
                    page.Tabs.Add(new FeedTab { Title = title, Url = url, Params = (string)tab["params"], Selected = (bool?)tab["selected"] ?? false });
            }
            return page;
        }
    }
}
