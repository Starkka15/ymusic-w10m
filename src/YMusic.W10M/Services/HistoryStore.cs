// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Listening time per song ("top tracks") and recent queue sessions ("play again"), after upstream's
// playhistory package: 200 history rows, 50 sessions, newest first.
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using YMusic.W10M.Models;

namespace YMusic.W10M.Services
{
    public sealed class PlaySession
    {
        public string Id;
        public string Title;
        public string Subtitle;
        public string Thumb;
        public int Index;
        public long PositionMs;
        public long DurationMs;
        public long UpdatedAt;
        public List<FeedItem> Items = new List<FeedItem>();
        /// <summary>The yt/queue arguments that fetch what follows the last item, when the queue continues.</summary>
        public JObject More;

        public string Line
        {
            get
            {
                string where = (Index + 1) + " of " + Items.Count;
                return string.IsNullOrEmpty(Subtitle) ? where : Subtitle + " · " + where;
            }
        }
    }

    public sealed class HistoryStore
    {
        public static readonly HistoryStore Instance = new HistoryStore();
        private const int MaxHistory = 200, MaxSessions = 50;

        private readonly JsonFile historyFile = new JsonFile("play-history.json");
        private readonly JsonFile sessionFile = new JsonFile("play-again.json");
        private readonly object gate = new object();
        private JArray history;      // {item, watchMs, at}
        private JArray sessions;

        public event Action SessionsChanged;

        private void Load()
        {
            if (history != null) return;
            history = historyFile.Read() as JArray ?? new JArray();
            sessions = sessionFile.Read() as JArray ?? new JArray();
        }

        public void AddWatchTime(FeedItem item, long milliseconds)
        {
            if (item == null || string.IsNullOrEmpty(item.Id) || milliseconds <= 0) return;
            lock (gate)
            {
                Load();
                JObject row = null;
                foreach (JObject each in history) if ((string)each["id"] == item.Id) { row = each; break; }
                if (row == null)
                {
                    row = new JObject { ["id"] = item.Id, ["watchMs"] = 0 };
                    history.Add(row);
                }
                row["item"] = item.ToJson();
                row["watchMs"] = ((long?)row["watchMs"] ?? 0) + milliseconds;
                row["at"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (history.Count > MaxHistory)
                {
                    var oldest = history.OrderBy(each => (long?)each["at"] ?? 0).First();
                    history.Remove(oldest);
                }
                historyFile.Write(history);
            }
        }

        /// <summary>Most listened first, as upstream's "top tracks".</summary>
        public List<FeedItem> TopTracks(int limit)
        {
            lock (gate)
            {
                Load();
                return history.OrderByDescending(each => (long?)each["watchMs"] ?? 0).ThenByDescending(each => (long?)each["at"] ?? 0)
                    .Take(limit).Select(each => FeedItem.From(each["item"])).Where(item => item != null).ToList();
            }
        }

        public List<FeedItem> RecentTracks(int limit)
        {
            lock (gate)
            {
                Load();
                return history.OrderByDescending(each => (long?)each["at"] ?? 0)
                    .Take(limit).Select(each => FeedItem.From(each["item"])).Where(item => item != null).ToList();
            }
        }

        public void SaveSession(PlaySession session)
        {
            if (session == null || session.Items.Count == 0) return;
            lock (gate)
            {
                Load();
                foreach (JObject each in sessions.ToList()) if ((string)each["id"] == session.Id) sessions.Remove(each);
                var items = new JArray();
                foreach (var item in session.Items.Take(500)) items.Add(item.ToJson());
                var row = new JObject
                {
                    ["id"] = session.Id, ["title"] = session.Title, ["subtitle"] = session.Subtitle, ["thumb"] = session.Thumb,
                    ["index"] = Math.Min(session.Index, items.Count - 1), ["positionMs"] = session.PositionMs, ["durationMs"] = session.DurationMs,
                    ["updatedAt"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["items"] = items,
                };
                if (session.More != null) row["more"] = session.More;
                sessions.Insert(0, row);
                while (sessions.Count > MaxSessions) sessions.RemoveAt(sessions.Count - 1);
                sessionFile.Write(sessions);
            }
            var handler = SessionsChanged;
            if (handler != null) handler();
        }

        public List<PlaySession> Sessions()
        {
            var result = new List<PlaySession>();
            lock (gate)
            {
                Load();
                foreach (JObject row in sessions)
                {
                    var session = new PlaySession
                    {
                        Id = (string)row["id"], Title = (string)row["title"] ?? "", Subtitle = (string)row["subtitle"] ?? "", Thumb = (string)row["thumb"],
                        Index = (int?)row["index"] ?? 0, PositionMs = (long?)row["positionMs"] ?? 0, DurationMs = (long?)row["durationMs"] ?? 0,
                        UpdatedAt = (long?)row["updatedAt"] ?? 0, More = row["more"] as JObject,
                    };
                    foreach (var raw in row["items"] as JArray ?? new JArray())
                    {
                        var item = FeedItem.From(raw);
                        if (item != null) session.Items.Add(item);
                    }
                    if (session.Items.Count > 0) result.Add(session);
                }
            }
            return result;
        }

        public void RemoveSession(string id)
        {
            lock (gate)
            {
                Load();
                foreach (JObject each in sessions.ToList()) if ((string)each["id"] == id) sessions.Remove(each);
                sessionFile.Write(sessions);
            }
            var handler = SessionsChanged;
            if (handler != null) handler();
        }
    }
}
