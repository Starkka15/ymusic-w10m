// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using Windows.Storage;
using YMusic.Core.Host;

namespace YMusic.W10M.Services
{
    /// <summary>The engine's settings protocol and the app's own switches, both in LocalSettings.</summary>
    public sealed class AppSettings : ISettingsStore
    {
        public static readonly AppSettings Instance = new AppSettings();
        private readonly ApplicationDataContainer engine =
            ApplicationData.Current.LocalSettings.CreateContainer("engine", ApplicationDataCreateDisposition.Always);
        private readonly ApplicationDataContainer app =
            ApplicationData.Current.LocalSettings.CreateContainer("app", ApplicationDataCreateDisposition.Always);

        public string GetString(string key, string fallback) { object v = Read(key); return v is string ? (string)v : fallback; }
        public bool GetBoolean(string key, bool fallback) { object v = Read(key); return v is bool ? (bool)v : fallback; }
        public int GetInt(string key, int fallback) { object v = Read(key); return v is int ? (int)v : fallback; }

        public void Set(string key, object value)
        {
            if (string.IsNullOrEmpty(key) || key.Length > 250) return;
            if (value == null) engine.Values.Remove(key);
            else if (value is string || value is bool || value is int) engine.Values[key] = value;
            else if (value is long) engine.Values[key] = (int)(long)value;
            else engine.Values[key] = value.ToString();
        }

        private object Read(string key)
        {
            object value;
            return !string.IsNullOrEmpty(key) && key.Length <= 250 && engine.Values.TryGetValue(key, out value) ? value : null;
        }

        /// <summary>Opus in WebM (YouTube's better audio). Turned off by itself if the phone cannot decode it.</summary>
        public bool Opus
        {
            get { object v; return !(app.Values.TryGetValue("opus", out v) && v is bool) || (bool)v; }
            set { app.Values["opus"] = value; }
        }

        public bool VerboseLog
        {
            get { object v; return app.Values.TryGetValue("verboseLog", out v) && v is bool && (bool)v; }
            set { app.Values["verboseLog"] = value; }
        }

        // ---- the app's own values ----

        public string AppString(string key, string fallback) { object v; return app.Values.TryGetValue(key, out v) && v is string ? (string)v : fallback; }
        public bool AppBool(string key, bool fallback) { object v; return app.Values.TryGetValue(key, out v) && v is bool ? (bool)v : fallback; }
        public double AppDouble(string key, double fallback) { object v; return app.Values.TryGetValue(key, out v) && v is double ? (double)v : fallback; }
        public int AppInt(string key, int fallback) { object v; return app.Values.TryGetValue(key, out v) && v is int ? (int)v : fallback; }
        public void AppSet(string key, object value) { if (value == null) app.Values.Remove(key); else app.Values[key] = value; }

        public bool Shuffle { get { return AppBool("player.shuffle", false); } set { AppSet("player.shuffle", value); } }
        /// <summary>None, All or One.</summary>
        public string LoopMode { get { return AppString("player.loopMode", "None"); } set { AppSet("player.loopMode", value); } }
        public double Speed { get { return AppDouble("player.speed", 1.0); } set { AppSet("player.speed", value); } }
        public int SleepMinutes { get { return AppInt("playback.sleepTimerMinutes", 30); } set { AppSet("playback.sleepTimerMinutes", value); } }
        public bool SponsorBlock { get { return AppBool("playback.sponsorBlock", true); } set { AppSet("playback.sponsorBlock", value); } }
        /// <summary>dark, light or amoled.</summary>
        public string Theme { get { return AppString("app.theme", "dark"); } set { AppSet("app.theme", value); } }
        /// <summary>RRGGBB, empty for the default.</summary>
        public string Accent { get { return AppString("theme.accent", ""); } set { AppSet("theme.accent", value); } }
        /// <summary>m4a or mp3.</summary>
        public string DownloadFormat { get { return AppString("download.format", "m4a"); } set { AppSet("download.format", value); } }
        /// <summary>best, medium or save.</summary>
        public string DownloadQuality { get { return AppString("download.quality", "best"); } set { AppSet("download.quality", value); } }
        /// <summary>Quick download: start with the saved format and quality without asking.</summary>
        public bool DownloadQuick { get { return AppBool("download.quick", false); } set { AppSet("download.quick", value); } }
        /// <summary>Show the video's picture on the now-playing page (streams only). Off: audio only, as before.</summary>
        public bool Video { get { return AppBool("video.on", false); } set { AppSet("video.on", value); } }
        /// <summary>YouTube's quality name: small (240p), medium (360p), large (480p), hd720.</summary>
        public string VideoQuality { get { return AppString("video.quality", "medium"); } set { AppSet("video.quality", value); } }
        /// <summary>Show captions (often the lyrics) on the now-playing page when the video has them.</summary>
        public bool Captions { get { return AppBool("captions.on", false); } set { AppSet("captions.on", value); } }
        public string LastSection { get { return AppString("nav.lastSection", "ytmusic"); } set { AppSet("nav.lastSection", value); } }

        // The engine reads these two itself, through the settings protocol.
        public bool StableVolume { get { return GetBoolean("playback.stableVolume", true); } set { Set("playback.stableVolume", value); } }
        public string UiLanguage { get { return GetString("app.uiLanguage", ""); } set { Set("app.uiLanguage", value); } }
    }
}
