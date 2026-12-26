// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The engine host: boots a YMusicV4 bundle (engine.js or player.js) and serves it the host
// protocols; follows :dynamic-engine / desktopRust ym-engine.
using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Host;

namespace YMusic.Core.Engine
{
    public sealed class EngineConfig
    {
        public int AppVersion;
        public IHttpBackend Http;
        public IHttpInterceptor Interceptor;
        public HostLog Log;
        public CookieJar Cookies;
        public ISettingsStore Settings;
        public Func<string, JToken> RemoteFeatures;
        public DiskCacheStore Cache;
        /// <summary>player.js only: the scraping engine it reaches through "host/main/".</summary>
        public Func<JsRuntime> Main;
        /// <summary>player.js only.</summary>
        public IMseHost Mse;
    }

    public sealed class DynamicEngine
    {
        private long nextLogKey;
        private MseVtable vtable;

        private DynamicEngine(JsRuntime runtime, HostLog log)
        {
            Runtime = runtime;
            Log = log;
        }

        public JsRuntime Runtime { get; }
        public HostLog Log { get; }
        public int BackendVersion { get; private set; }

        public static async Task<DynamicEngine> CreateAsync(string script, EngineConfig config, string name)
        {
            var log = config.Log ?? new HostLog(null);
            var runtime = await JsRuntime.CreateAsync(config.AppVersion, (level, message) =>
            {
                switch (level)
                {
                    case JsLogLevel.Debug: log.Debug(name, message); break;
                    case JsLogLevel.Info: log.Info(name, message); break;
                    case JsLogLevel.Error: log.Error(name, message); break;
                    default: log.Warn(name, message); break;
                }
            }).ConfigureAwait(false);
            var engine = new DynamicEngine(runtime, log);
            HttpProtocol.Install(runtime, config.Http, config.Interceptor, log);
            if (config.Cookies != null) SmallProtocols.InstallCookies(runtime, config.Cookies, log);
            if (config.Settings != null) SmallProtocols.InstallSettings(runtime, config.Settings, log);
            if (config.RemoteFeatures != null) SmallProtocols.InstallRemoteConfig(runtime, config.RemoteFeatures, log);
            SmallProtocols.InstallCapture(runtime, log);
            if (config.Cache != null) CacheProtocol.Install(runtime, config.Cache, log);
            if (config.Main != null) SmallProtocols.InstallMainProxy(runtime, config.Main, log);
            try
            {
                if (config.Mse != null)
                {
                    engine.vtable = new MseVtable(config.Mse, error => log.Error("mse", error));
                    await runtime.AttachMseHostAsync(engine.vtable.Host, engine.vtable.Table, engine.vtable).ConfigureAwait(false);
                }
                await runtime.EvalEngineAsync(script).ConfigureAwait(false);
            }
            catch (PipeException error)
            {
                await runtime.CloseAsync().ConfigureAwait(false);
                throw EngineException.Site("W20003", "engine load failed: " + error.Message);
            }
            return engine;
        }

        /// <summary>The post-boot round trip over the bundle-served "init" pipe.</summary>
        public async Task<int> HealthCheckAsync()
        {
            string body;
            try
            {
                body = await Runtime.OpenReadNowAsync("init").ConfigureAwait(false);
            }
            catch (PipeResetException reset) { throw EngineException.DecodeReset(reset.Reason); }
            catch (PipeException error) { throw EngineException.Site("W20004", "engine init failed: " + error.Message); }
            try
            {
                BackendVersion = (int)JObject.Parse(body)["backendVersion"];
            }
            catch (Exception)
            {
                throw EngineException.Site("W20004", "engine init returned a malformed head");
            }
            return BackendVersion;
        }

        /// <summary>One command: JSON args head out, the whole JSON result back.</summary>
        public async Task<JToken> JsonCommandAsync(string command, JObject args, CancellationToken cancel = default(CancellationToken))
        {
            Pipe pipe;
            try
            {
                pipe = await Runtime.OpenPipeAsync(command).ConfigureAwait(false);
            }
            catch (PipeException error) { throw EngineException.Site("W20018", command + ": " + error.Message); }
            using (pipe)
            using (cancel.Register(() => { var ignored = pipe.AbortAsync("cancelled"); }))
            {
                try
                {
                    var head = args != null ? (JObject)args.DeepClone() : new JObject();
                    head["logKey"] = Interlocked.Increment(ref nextLogKey);
                    await pipe.SendAsync(head.ToString(Formatting.None)).ConfigureAwait(false);
                    await pipe.CloseWriteAsync(null).ConfigureAwait(false);
                    var body = await pipe.ReadToEndAsync().ConfigureAwait(false);
                    await pipe.CloseReadAsync().ConfigureAwait(false);
                    if (body.Length == 0) return JValue.CreateNull();
                    try
                    {
                        using (var reader = new JsonTextReader(new System.IO.StringReader(Encoding.UTF8.GetString(body, 0, body.Length))) { DateParseHandling = DateParseHandling.None })
                            return JToken.ReadFrom(reader);
                    }
                    catch (JsonException error)
                    {
                        throw EngineException.Site("W20017", command + " returned a malformed result: " + error.Message);
                    }
                }
                catch (PipeResetException reset)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw EngineException.DecodeReset(reset.Reason);
                }
                catch (PipeException error)
                {
                    cancel.ThrowIfCancellationRequested();
                    throw EngineException.Site("W20018", command + ": " + error.Message);
                }
            }
        }

        /// <summary>Subscribes to a bundle push stream ("listen/player/status"): one JSON value per push.</summary>
        public async Task ListenAsync(string command, Action<JToken> onValue, CancellationToken cancel)
        {
            Pipe pipe;
            try
            {
                pipe = await Runtime.OpenPipeAsync(command).ConfigureAwait(false);
            }
            catch (PipeException error) { throw EngineException.Site("W20018", command + ": " + error.Message); }
            using (pipe)
            using (cancel.Register(() => { var ignored = pipe.AbortAsync("unsubscribed"); }))
            {
                var reader = new JsonPipeReader(pipe);
                try
                {
                    while (true)
                    {
                        var value = await reader.ReadValueAsync().ConfigureAwait(false);
                        if (value == null) break;
                        onValue(value);
                    }
                }
                catch (PipeResetException reset)
                {
                    if (!cancel.IsCancellationRequested) throw EngineException.DecodeReset(reset.Reason);
                }
                catch (PipeException)
                {
                    if (!cancel.IsCancellationRequested) throw;
                }
                await pipe.CloseWriteAsync(null).ConfigureAwait(false);
                await pipe.CloseReadAsync().ConfigureAwait(false);
            }
        }

        public async Task CloseAsync()
        {
            await Runtime.CloseAsync().ConfigureAwait(false);
            if (vtable != null) vtable.Dispose();
        }
    }
}
