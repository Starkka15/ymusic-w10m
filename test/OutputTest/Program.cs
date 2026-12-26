// PC check of the app's audio output: real bundles, real MediaStreamSource, sound from the speakers.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;
using YMusic.Core.Host;
using YMusic.Core.Media;
using YMusic.W10M.Services;

namespace OutputTest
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

        private static void Sink(string level, string tag, string message)
        {
            if (level == "D") return;
            if (tag == "http" || message.Contains("decodingInfo") || message.Contains("isTypeSupported") || message.Contains("mse caps") || message.Contains("mse append")) return;
            lock (ConsoleLock)
            {
                if (message.Length > 300) message = message.Substring(0, 300) + "...";
                Console.WriteLine(DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " [" + tag + "] " + message);
            }
        }

        private static async Task<int> Main(string[] args)
        {
            string videoId = args.Length > 0 && args[0] != "aac" && args[0] != "seek" ? args[0] : "dQw4w9WgXcQ";
            bool opus = Array.IndexOf(args, "aac") < 0;
            bool seek = Array.IndexOf(args, "seek") >= 0;
            string dist = Environment.GetEnvironmentVariable("YMUSIC_DIST") ?? @"H:\YMusicV4-src\engine-js\build\dist";
            string data = Path.Combine(Path.GetTempPath(), "ymusic-outputtest");
            Directory.CreateDirectory(data);
            var log = new HostLog(Sink);
            var jar = new CookieJar(null, doc => { });
            var settings = new MemorySettings();
            var http = new NetHttpBackend();
            var cache = new DiskCacheStore(Path.Combine(data, "cache"));
            var main = await DynamicEngine.CreateAsync(File.ReadAllText(Path.Combine(dist, "engine.js")),
                new EngineConfig { AppVersion = 41, Http = http, Log = log, Cookies = jar, Settings = settings, RemoteFeatures = key => null, Cache = cache }, "engine");
            await main.HealthCheckAsync();

            var output = new UwpMediaOutput(() => opus, (level, message) => Sink(level, "output", message));
            var mse = new MseCore(output, message => Sink("W", "mse", message));
            output.Attach(mse);
            output.Failed += (codec, detail) => Sink("W", "test", "DECODER FAILED " + codec + ": " + detail);
            output.SetNowPlaying("Output test", videoId, null);
            var player = await DynamicEngine.CreateAsync(File.ReadAllText(Path.Combine(dist, "player.js")),
                new EngineConfig { AppVersion = 41, Http = http, Log = log, Cookies = jar, Settings = settings, RemoteFeatures = key => null, Cache = cache, Main = () => main.Runtime, Mse = mse }, "player");
            await player.HealthCheckAsync();
            Console.WriteLine("shim: " + await PlayerShims.InstallAsync(player.Runtime, opus));
            await player.JsonCommandAsync("player/init", new JObject { ["width"] = 640, ["height"] = 360 });
            var stop = new CancellationTokenSource();
            var listening = player.ListenAsync("listen/player/status", value =>
            {
                var state = value["state"];
                if (state != null) Sink("I", "status", "state " + state.ToString(Formatting.None));
            }, stop.Token);
            await player.JsonCommandAsync("player/load", new JObject
            {
                ["videoId"] = videoId, ["audioOnly"] = true, ["playWhenReady"] = true, ["speed"] = "1.0", ["pitch"] = "1.0", ["loop"] = false,
            });
            for (int second = 1; second <= 40; second++)
            {
                await Task.Delay(1000);
                if (second % 4 == 0)
                    Sink("I", "test", "t+" + second + "s position=" + output.Position.ToString("F2") + " starving=" + output.Starving
                        + " buffered=[" + string.Join(",", Array.ConvertAll(mse.Buffered(true), x => x.ToString("F1"))) + "]");
                if (seek && second == 20)
                {
                    Sink("I", "test", "seek to 120 s");
                    await player.JsonCommandAsync("player/seek", new JObject { ["positionMs"] = 120000 });
                }
                if (seek && second == 30)
                {
                    Sink("I", "test", "pause");
                    await player.JsonCommandAsync("player/pause", new JObject());
                }
                if (seek && second == 34)
                {
                    Sink("I", "test", "play");
                    await player.JsonCommandAsync("player/play", new JObject());
                }
            }
            stop.Cancel();
            try { await listening; } catch (Exception) { }
            await player.CloseAsync();
            await main.CloseAsync();
            return 0;
        }
    }
}
