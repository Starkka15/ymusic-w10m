// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Boots YMusicV4's two JS bundles: engine.js (feeds, search) and player.js (YouTube's own player,
// headless, driving the Media Source host in YMusic.Core).
using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel;
using Windows.Storage;
using YMusic.Core.Engine;
using YMusic.Core.Host;
using YMusic.Core.Media;

namespace YMusic.W10M.Services
{
    public sealed class EngineHost
    {
        /// <summary>YMusicV4's versionCode at the commit the bundles were built from (4.0.30).</summary>
        public const int UpstreamVersionCode = 41;

        public static readonly EngineHost Instance = new EngineHost();

        private readonly object gate = new object();
        private readonly HostLog log = new HostLog(AppLog.Write);
        private CookieJar jar;
        private IHttpBackend http;
        private DiskCacheStore cache;
        private Task<DynamicEngine> mainTask;
        private Task<DynamicEngine> playerTask;

        public UwpMediaOutput Output { get; private set; }
        public MseCore Mse { get; private set; }

        private void EnsureShared()
        {
            if (jar != null) return;
            string local = ApplicationData.Current.LocalFolder.Path;
            string cookieFile = Path.Combine(local, "cookies.json");
            string saved = null;
            try { if (File.Exists(cookieFile)) saved = File.ReadAllText(cookieFile); } catch (Exception) { }
            jar = new CookieJar(saved, document =>
            {
                try { File.WriteAllText(cookieFile, document); }
                catch (Exception error) { AppLog.Warn("cookies", "save failed: " + error.Message); }
            });
            http = new WinRtHttpBackend();
            cache = new DiskCacheStore(Path.Combine(ApplicationData.Current.LocalCacheFolder.Path, "engine-cache"));
            Output = new UwpMediaOutput(() => AppSettings.Instance.Opus, () => AppSettings.Instance.Video, (level, message) => AppLog.Write(level, "output", message));
            Mse = new MseCore(Output, message => AppLog.Warn("mse", message));
            Output.Attach(Mse);
        }

        private EngineConfig Config()
        {
            return new EngineConfig
            {
                AppVersion = UpstreamVersionCode, Http = http, Log = log, Cookies = jar,
                Settings = AppSettings.Instance, RemoteFeatures = key => null, Cache = cache,
            };
        }

        private static string Bundle(string name)
        {
            return File.ReadAllText(Path.Combine(Package.Current.InstalledLocation.Path, "Engine", name));
        }

        /// <summary>The feed engine; started on first use, restarted after a failed start.</summary>
        public Task<DynamicEngine> MainAsync()
        {
            lock (gate)
            {
                if (mainTask == null || mainTask.IsFaulted || mainTask.IsCanceled) mainTask = Task.Run(StartMainAsync);
                return mainTask;
            }
        }

        private async Task<DynamicEngine> StartMainAsync()
        {
            lock (gate) EnsureShared();
            var started = DateTime.UtcNow;
            var engine = await DynamicEngine.CreateAsync(Bundle("engine.js"), Config(), "engine").ConfigureAwait(false);
            int version = await engine.HealthCheckAsync().ConfigureAwait(false);
            AppLog.Info("host", "engine.js " + version + " up in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + " ms");
            return engine;
        }

        /// <summary>The player engine, initialized (player/init done) and with its codec shim installed.</summary>
        public Task<DynamicEngine> PlayerAsync()
        {
            lock (gate)
            {
                if (playerTask == null || playerTask.IsFaulted || playerTask.IsCanceled) playerTask = Task.Run(StartPlayerAsync);
                return playerTask;
            }
        }

        private async Task<DynamicEngine> StartPlayerAsync()
        {
            var main = await MainAsync().ConfigureAwait(false);
            var started = DateTime.UtcNow;
            var config = Config();
            config.Main = () => main.Runtime;
            config.Mse = Mse;
            var engine = await DynamicEngine.CreateAsync(Bundle("player.js"), config, "player").ConfigureAwait(false);
            try
            {
                int version = await engine.HealthCheckAsync().ConfigureAwait(false);
                string shim = await PlayerShims.InstallAsync(engine.Runtime, AppSettings.Instance.Opus).ConfigureAwait(false);
                await engine.JsonCommandAsync("player/init", new JObject { ["width"] = 640, ["height"] = 360 }).ConfigureAwait(false);
                AppLog.Info("host", "player.js " + version + " ready in " + (int)(DateTime.UtcNow - started).TotalMilliseconds + " ms, shim " + shim);
                return engine;
            }
            catch (Exception)
            {
                try { await engine.CloseAsync().ConfigureAwait(false); } catch (Exception) { }
                throw;
            }
        }

        /// <summary>Throws the player page away; the next <see cref="PlayerAsync"/> starts a new one (a new YouTube session).</summary>
        public async Task ResetPlayerAsync()
        {
            Task<DynamicEngine> old;
            lock (gate) { old = playerTask; playerTask = null; }
            if (old == null) return;
            try { var engine = await old.ConfigureAwait(false); await engine.CloseAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }

        /// <summary>Restarts both engines, for a change of account or language that pages cached in memory would hide.</summary>
        public async Task ResetAllAsync()
        {
            await ResetPlayerAsync().ConfigureAwait(false);
            Task<DynamicEngine> old;
            lock (gate) { old = mainTask; mainTask = null; }
            if (old == null) return;
            try { var engine = await old.ConfigureAwait(false); await engine.CloseAsync().ConfigureAwait(false); }
            catch (Exception) { }
        }

        public CookieJar Cookies { get { lock (gate) EnsureShared(); return jar; } }
        public IHttpBackend Http { get { lock (gate) EnsureShared(); return http; } }
        /// <summary>Whether the player page has been asked for at all (it is slow to start, so nothing should start it just to stop it).</summary>
        public bool PlayerStarted { get { lock (gate) return playerTask != null; } }

        /// <summary>One feed command on the main engine.</summary>
        public async Task<JToken> FeedAsync(string command, JObject args)
        {
            var main = await MainAsync().ConfigureAwait(false);
            return await main.JsonCommandAsync(command, args).ConfigureAwait(false);
        }
    }
}
