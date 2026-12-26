// PC harness: boots the real bundles against the C# host, outside the app.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;
using YMusic.Core.Host;

namespace HostTest
{
    internal sealed class MemorySettings : ISettingsStore
    {
        private readonly Dictionary<string, object> values = new Dictionary<string, object>();
        public string GetString(string key, string fallback) { object v; return values.TryGetValue(key, out v) && v is string ? (string)v : fallback; }
        public bool GetBoolean(string key, bool fallback) { object v; return values.TryGetValue(key, out v) && v is bool ? (bool)v : fallback; }
        public int GetInt(string key, int fallback) { object v; return values.TryGetValue(key, out v) && v is int ? (int)v : fallback; }
        public void Set(string key, object value) { values[key] = value; }
    }

    internal static class Program
    {
        private static readonly object ConsoleLock = new object();
        private static bool verbose;

        private static void Sink(string level, string tag, string message)
        {
            if (!verbose && level == "D") return;
            lock (ConsoleLock)
            {
                if (message.Length > 400) message = message.Substring(0, 400) + "...";
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " [" + tag + "] " + message);
            }
        }

        private static async Task<int> Main(string[] args)
        {
            string dist = Environment.GetEnvironmentVariable("YMUSIC_DIST") ?? @"H:\YMusicV4-src\engine-js\build\dist";
            string data = Path.Combine(Path.GetTempPath(), "ymusic-hosttest");
            Directory.CreateDirectory(data);
            verbose = Array.IndexOf(args, "-v") >= 0;
            string mode = args.Length > 0 ? args[0] : "home";
            var log = new HostLog(Sink);
            string cookieFile = Path.Combine(data, "cookies.json");
            var jar = new CookieJar(File.Exists(cookieFile) ? File.ReadAllText(cookieFile) : null, doc => File.WriteAllText(cookieFile, doc));
            var settings = new MemorySettings();
            var http = new NetHttpBackend();
            var cache = new DiskCacheStore(Path.Combine(data, "cache"));

            var mainConfig = new EngineConfig
            {
                AppVersion = 41, Http = http, Log = log, Cookies = jar, Settings = settings,
                RemoteFeatures = key => null, Cache = cache,
            };
            var started = DateTime.UtcNow;
            var main = await DynamicEngine.CreateAsync(File.ReadAllText(Path.Combine(dist, "engine.js")), mainConfig, "engine");
            Console.WriteLine("engine.js backendVersion=" + await main.HealthCheckAsync() + " in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms");

            if (mode == "home" || mode == "search")
            {
                JToken page = mode == "home"
                    ? await main.JsonCommandAsync("ytmusic/home", new JObject())
                    : await main.JsonCommandAsync("ytmusic/search", new JObject { ["query"] = args.Length > 1 && args[1] != "-v" ? args[1] : "daft punk" });
                var sections = page["sections"] as JArray ?? new JArray();
                Console.WriteLine("sections=" + sections.Count);
                foreach (var section in sections)
                {
                    var items = section["items"] as JArray ?? new JArray();
                    Console.WriteLine("  [" + (string)section["layout"] + "] " + (section["header"] != null && section["header"].Type == JTokenType.Object ? (string)section["header"]["title"] : "") + " (" + items.Count + ")");
                    for (int i = 0; i < Math.Min(3, items.Count); i++)
                        Console.WriteLine("      " + (string)items[i]["kind"] + " " + (string)items[i]["id"] + " | " + (string)items[i]["title"] + " | " + (string)items[i]["subtitleLine1"]);
                }
                if (verbose) File.WriteAllText(Path.Combine(data, mode + ".json"), page.ToString(Formatting.Indented));
            }
            else if (mode == "play")
            {
                string videoId = args.Length > 1 ? args[1] : "dQw4w9WgXcQ";
                var mse = new RecordingMse(Path.Combine(data, "mse"), Sink);
                var playerConfig = new EngineConfig
                {
                    AppVersion = 41, Http = http, Log = log, Cookies = jar, Settings = settings,
                    RemoteFeatures = key => null, Cache = cache, Main = () => main.Runtime, Mse = mse,
                };
                started = DateTime.UtcNow;
                var player = await DynamicEngine.CreateAsync(File.ReadAllText(Path.Combine(dist, "player.js")), playerConfig, "player");
                Console.WriteLine("shims: " + await PlayerShims.InstallAsync(player.Runtime, Array.IndexOf(args, "--aac") < 0));
                Console.WriteLine("player.js backendVersion=" + await player.HealthCheckAsync() + " in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms");
                var stop = new CancellationTokenSource();
                started = DateTime.UtcNow;
                var init = await player.JsonCommandAsync("player/init", new JObject { ["width"] = 640, ["height"] = 360 });
                Console.WriteLine("player/init in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms: " + init.ToString(Formatting.None));
                // The status stream snapshots the player, so it can only be opened after player/init.
                var listening = player.ListenAsync("listen/player/status", value => Sink("I", "status", value.ToString(Formatting.None)), stop.Token);
                started = DateTime.UtcNow;
                var load = await player.JsonCommandAsync("player/load", new JObject
                {
                    ["videoId"] = videoId, ["audioOnly"] = true, ["playWhenReady"] = true, ["speed"] = "1.0", ["pitch"] = "1.0", ["loop"] = false,
                });
                Console.WriteLine("player/load in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms: " + load.ToString(Formatting.None));
                await Task.Delay(Array.IndexOf(args, "--short") >= 0 ? 3000 : 20000);
                Console.WriteLine(mse.Summary());
                stop.Cancel();
                try { await listening; } catch (Exception error) { Console.WriteLine("listen ended: " + error); }
                await player.CloseAsync();
            }
            await main.CloseAsync();
            return 0;
        }
    }
}
