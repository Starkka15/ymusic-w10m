// PC harness: boots the real bundles against the C# host, outside the app.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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

            if (mode == "cmd")
            {
                // cmd <command> [json args]: one feed command, a summary of what came back.
                var cmdArgs = args.Length > 2 && args[2] != "-v" ? JObject.Parse(args[2]) : new JObject();
                JToken answer;
                try { answer = await main.JsonCommandAsync(args[1], cmdArgs); }
                catch (Exception error) { Console.WriteLine("FAILED " + error.Message); return 0; }
                File.WriteAllText(Path.Combine(data, "cmd.json"), answer.ToString(Formatting.Indented));
                var cmdSections = answer["sections"] as JArray;
                if (cmdSections == null) { string text = answer.ToString(Formatting.None); Console.WriteLine(text.Length > 1500 ? text.Substring(0, 1500) : text); return 0; }
                Console.WriteLine("sections=" + cmdSections.Count + " continuation=" + ((string)answer["continuation"] != null) + " chips=" + ((answer["chips"] as JArray)?.Count ?? 0)
                    + " tabs=" + ((answer["pageTabs"] as JArray)?.Count ?? 0) + " filters=" + ((answer["filterGroups"] as JArray)?.Count ?? 0) + " header=" + (answer["pageHeader"]?.ToString(Formatting.None) ?? ""));
                foreach (var section in cmdSections)
                {
                    var items = section["items"] as JArray ?? new JArray();
                    Console.WriteLine("  [" + (string)section["layout"] + "] " + (section["header"] != null && section["header"].Type == JTokenType.Object ? (string)section["header"]["title"] + " cta=" + (string)section["header"]["ctaDeeplink"] : "") + " (" + items.Count + ")");
                    for (int i = 0; i < Math.Min(2, items.Count); i++)
                        Console.WriteLine("      " + (string)items[i]["kind"] + " " + (string)items[i]["id"] + " | " + (string)items[i]["title"] + " | " + (string)items[i]["url"] + " | ch=" + (string)items[i]["channelUrl"]);
                }
                return 0;
            }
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
            else if (mode == "download")
            {
                // download [id] [mp4a|opus]: the audio file through the SABR client, as the app's downloads do.
                string videoId = args.Length > 1 ? args[1] : "dQw4w9WgXcQ";
                string codec = args.Length > 2 && args[2] == "opus" ? "opus" : "mp4a";
                var mse = new RecordingMse(Path.Combine(data, "mse"), Sink);
                var playerConfig = new EngineConfig
                {
                    AppVersion = 41, Http = http, Log = log, Cookies = jar, Settings = settings,
                    RemoteFeatures = key => null, Cache = cache, Main = () => main.Runtime, Mse = mse,
                };
                var player = await DynamicEngine.CreateAsync(File.ReadAllText(Path.Combine(dist, "player.js")), playerConfig, "player");
                await PlayerShims.InstallAsync(player.Runtime, true);
                await player.HealthCheckAsync();
                await player.JsonCommandAsync("player/init", new JObject { ["width"] = 640, ["height"] = 360 });
                started = DateTime.UtcNow;
                var response = await player.JsonCommandAsync("player/playerResponse", new JObject { ["videoId"] = videoId });
                Console.WriteLine("playerResponse in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms keys=" + string.Join(",", ((JObject)response).Properties().Select(p => p.Name)));
                var minted = await player.JsonCommandAsync("player/mintPo", new JObject { ["videoId"] = videoId });
                string token = (string)minted["contentPoToken"];
                Console.WriteLine("mintPo tokenLen=" + (token ?? "").Length);
                var spec = YMusic.Core.Media.SabrSpec.From(videoId, response, token);
                foreach (var f in spec.Formats.Where(f => f.IsAudio)) Console.WriteLine("  audio itag=" + f.Itag + " " + f.MimeType + " len=" + f.ContentLength + " drc=" + f.IsDrc + " def=" + f.AudioIsDefault);
                var audio = spec.PickAudio(codec, 2);
                Console.WriteLine("picked itag=" + audio.Itag + " \"" + spec.Title + "\" by " + spec.Author);
                string target = Path.Combine(data, videoId + (codec == "opus" ? ".webm" : ".m4a"));
                started = DateTime.UtcNow;
                using (var file = new FileStream(target, FileMode.Create, FileAccess.ReadWrite))
                    await new YMusic.Core.Media.SabrSession(message => Console.WriteLine(message)).DownloadAsync(http, spec, audio, file, null, CancellationToken.None);
                Console.WriteLine("downloaded " + new FileInfo(target).Length + " of " + audio.ContentLength + " bytes in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms -> " + target);
                await player.CloseAsync();
            }
            await main.CloseAsync();
            return 0;
        }
    }
}
