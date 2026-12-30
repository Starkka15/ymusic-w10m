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
                    ["videoId"] = videoId, ["audioOnly"] = Array.IndexOf(args, "--video") < 0, ["quality"] = "medium", ["width"] = 640, ["height"] = 360,
                    ["playWhenReady"] = true, ["speed"] = "1.0", ["pitch"] = "1.0", ["loop"] = false,
                });
                Console.WriteLine("player/load in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + "ms: " + load.ToString(Formatting.None));
                await Task.Delay(Array.IndexOf(args, "--short") >= 0 ? 3000 : 20000);
                Console.WriteLine(mse.Summary());
                if (Array.IndexOf(args, "--video") >= 0)
                {
                    // The picture as the phone would hand it to its decoder: the buffered frames in byte-stream form.
                    var videoTrack = mse.Core.VideoTrack;
                    var info = videoTrack.Track;
                    Console.WriteLine("video track: " + (info == null ? "none" : info.Codec + " " + info.Width + "x" + info.Height + " private=" + info.CodecPrivate.Length));
                    string h264 = Path.Combine(data, "video.h264");
                    int frames = 0, keys = 0;
                    using (var file = File.Create(h264))
                    {
                        var sample = videoTrack.At(videoTrack.IndexAt(0.0));
                        while (sample != null && frames < 600)
                        {
                            byte[] bytes = YMusic.Core.Media.H264.ToByteStream(sample);
                            file.Write(bytes, 0, bytes.Length);
                            frames++;
                            if (sample.Sync) keys++;
                            sample = videoTrack.NextAfter(sample);
                        }
                    }
                    Console.WriteLine("wrote " + frames + " frames (" + keys + " key) to " + h264);
                }
                stop.Cancel();
                try { await listening; } catch (Exception error) { Console.WriteLine("listen ended: " + error); }
                await player.CloseAsync();
            }
            else if (mode == "mp3")
            {
                // Encodes ten seconds of a two-tone stereo test signal with each of upstream's three encodings.
                string folder = Path.Combine(Path.GetTempPath(), "ymusic-hosttest");
                Directory.CreateDirectory(folder);
                string wav = Path.Combine(folder, "tone.wav");
                const int Rate = 44100, Seconds = 10;
                using (var writer = new BinaryWriter(File.Create(wav)))
                {
                    int bytes = Rate * Seconds * 4;
                    writer.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + bytes); writer.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
                    writer.Write(16); writer.Write((short)1); writer.Write((short)2); writer.Write(Rate); writer.Write(Rate * 4); writer.Write((short)4); writer.Write((short)16);
                    writer.Write(System.Text.Encoding.ASCII.GetBytes("data")); writer.Write(bytes);
                    for (int i = 0; i < Rate * Seconds; i++)
                    {
                        writer.Write((short)(Math.Sin(2 * Math.PI * 440 * i / Rate) * 12000));
                        writer.Write((short)(Math.Sin(2 * Math.PI * 660 * i / Rate) * 12000));
                    }
                }
                foreach (string quality in new[] { "save", "medium", "best" })
                {
                    string mp3 = Path.Combine(folder, "tone-" + quality + ".mp3");
                    YMusic.Core.Media.Mp3Encoder.Encode(wav, mp3, quality, "Test tone é", "HostTest", "dQw4w9WgXcQ", null, null, System.Threading.CancellationToken.None);
                    Console.WriteLine(quality + ": " + new FileInfo(mp3).Length + " bytes -> " + mp3);
                }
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
                if (codec == "opus")
                {
                    string oggPath = Path.Combine(data, videoId + ".opus");
                    using (var input = File.OpenRead(target))
                    using (var output = File.Create(oggPath))
                        YMusic.Core.Media.OggOpus.FromWebm(input, output, spec.Title, spec.Author, videoId);
                    Console.WriteLine("ogg " + new FileInfo(oggPath).Length + " bytes -> " + oggPath);
                }
                if (Array.IndexOf(args, "--resume") >= 0)
                {
                    // Stop a second download partway, carry on from its saved position, and compare with the whole one.
                    string again = target + ".resumed";
                    string saved = null;
                    var halt = new CancellationTokenSource();
                    var first = new YMusic.Core.Media.SabrSession(message => { });
                    using (var file = new FileStream(again, FileMode.Create, FileAccess.ReadWrite))
                    {
                        try { await first.DownloadAsync(http, spec, audio, file, (done, total) => { if (done > total / 3) halt.Cancel(); }, halt.Token); }
                        catch (OperationCanceledException) { }
                        saved = first.SaveCursor();
                        Console.WriteLine("stopped at " + file.Length + " bytes, cursor " + saved);
                    }
                    var second = new YMusic.Core.Media.SabrSession(message => { });
                    using (var file = new FileStream(again, FileMode.Open, FileAccess.ReadWrite))
                    {
                        bool restored = second.RestoreCursor(saved, audio, file);
                        Console.WriteLine("restored=" + restored + " file cut to " + file.Length);
                        if (!restored) file.SetLength(0);
                        await second.DownloadAsync(http, spec, audio, file, null, CancellationToken.None);
                    }
                    bool same = File.ReadAllBytes(target).SequenceEqual(File.ReadAllBytes(again));
                    Console.WriteLine("resumed file " + new FileInfo(again).Length + " bytes, identical to the whole download: " + same);
                }
                await player.CloseAsync();
            }
            await main.CloseAsync();
            return 0;
        }
    }
}
