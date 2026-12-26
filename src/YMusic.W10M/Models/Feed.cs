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

        public bool Playable { get { return Kind == "video" && !string.IsNullOrEmpty(Id); } }
        /// <summary>Square art corners: round for artists and channels.</summary>
        public Windows.UI.Xaml.CornerRadius Corner { get { return new Windows.UI.Xaml.CornerRadius(Round ? 200 : 4); } }

        public static FeedItem From(JToken raw)
        {
            if (raw == null || raw.Type != JTokenType.Object) return null;
            string kind = (string)raw["kind"];
            string title = (string)raw["title"];
            if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(title)) return null;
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
        /// <summary>"grid" sections scroll sideways as cards; everything else is a list.</summary>
        public bool Cards { get; set; }
        public List<FeedItem> Items { get; } = new List<FeedItem>();
    }

    public sealed class FeedChip
    {
        public string Title { get; set; }
        public string Token { get; set; }
    }

    public sealed class FeedPage
    {
        public List<FeedSection> Sections { get; } = new List<FeedSection>();
        public List<FeedChip> Chips { get; } = new List<FeedChip>();
        public string Continuation { get; set; }
        public string Title { get; set; }

        public static FeedPage From(JToken raw)
        {
            var page = new FeedPage();
            if (raw == null || raw.Type != JTokenType.Object) return page;
            page.Continuation = (string)raw["continuation"];
            var header = raw["pageHeader"] as JObject;
            if (header != null) page.Title = (string)header["title"];
            foreach (var rawSection in raw["sections"] as JArray ?? new JArray())
            {
                var section = new FeedSection { Cards = (string)rawSection["layout"] == "grid" };
                var sectionHeader = rawSection["header"] as JObject;
                if (sectionHeader != null) section.Title = (string)sectionHeader["title"];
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
            return page;
        }
    }
}
