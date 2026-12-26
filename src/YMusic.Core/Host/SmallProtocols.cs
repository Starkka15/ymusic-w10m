// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The one-shot host protocols: cookies, settings, remote config, log capture, main-engine proxy.
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;

namespace YMusic.Core.Host
{
    /// <summary>The app's typed key-value settings, shared with the bundle.</summary>
    public interface ISettingsStore
    {
        string GetString(string key, string fallback);
        bool GetBoolean(string key, bool fallback);
        int GetInt(string key, int fallback);
        void Set(string key, object value);
    }

    internal static class SmallProtocols
    {
        public static void InstallCookies(JsRuntime runtime, CookieJar jar, HostLog log)
        {
            runtime.OnAccept("cookie/get", pipe => Serve.Run(pipe, log, "cookie/get", "W20006", "W20007", async request =>
            {
                var url = CookieUrl(request);
                var body = new JObject();
                foreach (var cookie in jar.LoadForRequest(url)) body[cookie.Key] = cookie.Value;
                await request.SendJsonAsync(body).ConfigureAwait(false);
            }));
            runtime.OnAccept("cookie/set", pipe => Serve.Run(pipe, log, "cookie/set", "W20006", "W20007", request =>
            {
                var url = CookieUrl(request);
                var values = new List<string>();
                var list = request.Head["setCookie"] as JArray;
                if (list != null)
                {
                    foreach (var item in list)
                    {
                        var text = item.Type == JTokenType.String ? (string)item : null;
                        if (!string.IsNullOrEmpty(text)) values.Add(text);
                    }
                }
                if (values.Count == 0) throw new RequestException("cookie request missing 'setCookie'");
                jar.SaveFromResponse(url, values);
                return Task.FromResult(true);
            }));
        }

        private static Uri CookieUrl(OneShot request)
        {
            string raw;
            try { raw = request.RequiredString("url"); }
            catch (RequestException) { throw new RequestException("cookie request missing 'url'"); }
            Uri url;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out url) || (url.Scheme != "http" && url.Scheme != "https") || url.Host.Length == 0)
                throw new RequestException("cookie request has an invalid 'url': " + raw);
            return url;
        }

        public static void InstallSettings(JsRuntime runtime, ISettingsStore store, HostLog log)
        {
            runtime.OnAccept("settings/get", pipe => Serve.Run(pipe, log, "settings/get", "W20012", "W20013", async request =>
            {
                var key = request.RequiredString("key");
                var fallback = Typed(request, "default");
                object value;
                if (fallback is string) value = store.GetString(key, (string)fallback);
                else if (fallback is bool) value = store.GetBoolean(key, (bool)fallback);
                else value = store.GetInt(key, (int)fallback);
                await request.SendJsonAsync(new JObject { ["value"] = JToken.FromObject(value) }).ConfigureAwait(false);
            }));
            runtime.OnAccept("settings/set", pipe => Serve.Run(pipe, log, "settings/set", "W20012", "W20013", request =>
            {
                store.Set(request.RequiredString("key"), Typed(request, "value"));
                return Task.FromResult(true);
            }));
        }

        private static object Typed(OneShot request, string field)
        {
            var kind = request.RequiredString("type");
            var raw = request.Head[field] as JValue;
            if (raw == null || raw.Type == JTokenType.Null) throw new RequestException("settings request missing '" + field + "'");
            switch (kind)
            {
                case "string":
                    return raw.Type == JTokenType.String ? (string)raw : raw.ToString(Newtonsoft.Json.Formatting.None);
                case "boolean":
                    if (raw.Type != JTokenType.Boolean) throw new RequestException("settings request has an invalid '" + field + "'");
                    return (bool)raw;
                case "int":
                    if (raw.Type != JTokenType.Integer) throw new RequestException("settings request has an invalid '" + field + "'");
                    long number = (long)raw;
                    if (number < int.MinValue || number > int.MaxValue) throw new RequestException("settings request has an invalid '" + field + "'");
                    return (int)number;
                default:
                    throw new RequestException("settings request has an invalid 'type'");
            }
        }

        public static void InstallRemoteConfig(JsRuntime runtime, Func<string, JToken> lookup, HostLog log)
        {
            runtime.OnAccept("remote-config/get", pipe => Serve.Run(pipe, log, "remote-config/get", "W20014", "W20014", async request =>
            {
                var value = lookup(request.RequiredString("key"));
                var body = new JObject();
                if (value != null && value.Type != JTokenType.Null) body["value"] = value;
                await request.SendJsonAsync(body).ConfigureAwait(false);
            }));
        }

        /// <summary>The bundle reports a failure it wants on record; here it goes to the log.</summary>
        public static void InstallCapture(JsRuntime runtime, HostLog log)
        {
            runtime.OnAccept("log/capture", pipe => Serve.Run(pipe, log, "log/capture", "W20016", "W20016", request =>
            {
                log.Error("capture", ((string)request.Head["code"] ?? "W20015") + " " + ((string)request.Head["message"] ?? ""));
                return Task.FromResult(true);
            }));
        }

        /// <summary>player.js reaching the scraping engine: "host/main/&lt;command&gt;" is spliced onto that engine.</summary>
        public static void InstallMainProxy(JsRuntime runtime, Func<JsRuntime> main, HostLog log)
        {
            const string prefix = "host/main/";
            runtime.OnAcceptPrefix(prefix, async pipe =>
            {
                var command = pipe.Command.Substring(prefix.Length);
                var target = main();
                Pipe mainPipe = null;
                WireError refusal = null;
                if (command.Length == 0) refusal = new WireError("W20019", "main-proxy missing command");
                else if (target == null) refusal = new WireError("W20020", "no main engine");
                else
                {
                    try { mainPipe = await target.OpenPipeAsync(command).ConfigureAwait(false); }
                    catch (PipeException error) { refusal = new WireError("W20020", "main engine refused " + command + ": " + error.Message); }
                }
                if (refusal != null)
                {
                    log.Warn("main", refusal.Code + " " + refusal.Message);
                    await pipe.CloseReadAsync().ConfigureAwait(false);
                    await pipe.CloseWriteAsync(refusal.ToReason()).ConfigureAwait(false);
                    return;
                }
                using (mainPipe)
                {
                    await Task.WhenAll(Copy(pipe, mainPipe), Copy(mainPipe, pipe)).ConfigureAwait(false);
                    await mainPipe.CloseReadAsync().ConfigureAwait(false);
                }
                await pipe.CloseReadAsync().ConfigureAwait(false);
            });
        }

        private static async Task Copy(Pipe from, Pipe to)
        {
            while (true)
            {
                byte[] chunk;
                try
                {
                    chunk = await from.ReceiveAsync(JsRuntime.PipeCap).ConfigureAwait(false);
                }
                catch (PipeResetException reset)
                {
                    await to.CloseWriteAsync(reset.Reason).ConfigureAwait(false);
                    return;
                }
                catch (PipeException error)
                {
                    await to.CloseWriteAsync("main-proxy copy failed: " + error.Message).ConfigureAwait(false);
                    return;
                }
                if (chunk == null)
                {
                    await to.CloseWriteAsync(null).ConfigureAwait(false);
                    return;
                }
                try
                {
                    await to.SendAsync(chunk).ConfigureAwait(false);
                }
                catch (PipeException)
                {
                    await from.CloseReadAsync().ConfigureAwait(false);
                    return;
                }
            }
        }
    }
}
