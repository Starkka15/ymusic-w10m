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
    }
}
