// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The YouTube sign-in: cookies only, as upstream. They come from the sign-in web view or from a pasted
// or imported export, go into the engine's jar, and the engine does the rest.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.ApplicationModel.Core;
using Windows.UI.Core;
using Windows.Web.Http.Filters;
using YMusic.Core.Host;

namespace YMusic.W10M.Services
{
    public sealed class AccountService : INotifyPropertyChanged
    {
        public static readonly AccountService Instance = new AccountService();

        // Any one of these, present for youtube.com, is what the engine calls signed in.
        private static readonly string[] SignInCookies = { "LOGIN_INFO", "SAPISID", "APISID", "HSID", "SSID", "SIDCC", "__Secure-1PAPISID", "__Secure-3PAPISID" };

        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>Raised after signing in, out, or switching: every account-dependent page should reload.</summary>
        public event Action AccountChanged;

        public bool SignedIn { get; private set; }
        public string Name { get; private set; } = "";
        public string Email { get; private set; } = "";
        public string Handle { get; private set; } = "";
        public string ChannelId { get; private set; } = "";
        public string Thumb { get; private set; }
        private bool started;

        private void Changed()
        {
            var dispatcher = CoreApplication.MainView.Dispatcher;
            Action raise = () => { var handler = PropertyChanged; if (handler != null) handler(this, new PropertyChangedEventArgs("")); };
            if (dispatcher.HasThreadAccess) raise();
            else { var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => raise()); }
        }

        private void Apply(JToken account)
        {
            SignedIn = (bool?)account["signedIn"] ?? false;
            Name = (string)account["name"] ?? "";
            Email = (string)account["email"] ?? "";
            Handle = (string)account["handle"] ?? "";
            ChannelId = (string)account["channelId"] ?? "";
            Thumb = null;
            foreach (var thumb in account["thumbs"] as JArray ?? new JArray())
            {
                string url = (string)thumb["url"];
                if (!string.IsNullOrEmpty(url)) Thumb = url.StartsWith("//") ? "https:" + url : url;
            }
            Changed();
        }

        /// <summary>At startup: the cached account card, no network unless the engine needs it.</summary>
        public async Task StartAsync()
        {
            if (started) return;
            started = true;
            try
            {
                var status = await EngineHost.Instance.FeedAsync("yt/login/status", new JObject());
                if (!((bool?)status["signedIn"] ?? false)) { SignedIn = false; Changed(); return; }
                Apply(await EngineHost.Instance.FeedAsync("yt/account", new JObject()));
            }
            catch (Exception error) { AppLog.Warn("account", "startup check failed: " + error.Message); }
        }

        public async Task<bool> CheckSignedInAsync()
        {
            var status = await EngineHost.Instance.FeedAsync("yt/login/status", new JObject());
            return (bool?)status["signedIn"] ?? false;
        }

        /// <summary>After the cookies changed: refresh the session, fetch the account card, tell the pages.</summary>
        public async Task RefreshAsync()
        {
            try
            {
                await EngineHost.Instance.FeedAsync("yt/session/refresh", new JObject());
                Apply(await EngineHost.Instance.FeedAsync("yt/account", new JObject { ["refresh"] = true }));
            }
            catch (Exception error)
            {
                AppLog.Warn("account", "refresh failed: " + error.Message);
                try { SignedIn = await CheckSignedInAsync(); } catch (Exception) { }
                Changed();
            }
            // The player page holds its own session; it has to start over under the new account.
            try { await EngineHost.Instance.ResetPlayerAsync(); } catch (Exception) { }
            RaiseAccountChanged();
        }

        /// <summary>The language or region changed: pages fetched before are stale, like after an account change.</summary>
        public void NotifyContentChanged() { RaiseAccountChanged(); }

        private void RaiseAccountChanged()
        {
            var dispatcher = CoreApplication.MainView.Dispatcher;
            var ignored = dispatcher.RunAsync(CoreDispatcherPriority.Normal, () => { var handler = AccountChanged; if (handler != null) handler(); });
        }

        public async Task SignOutAsync()
        {
            try
            {
                await EngineHost.Instance.FeedAsync("yt/logout", new JObject());
                await EngineHost.Instance.FeedAsync("yt/session/refresh", new JObject());
            }
            catch (Exception error) { AppLog.Warn("account", "sign-out: " + error.Message); }
            ClearWebViewCookies();
            SignedIn = false;
            Name = Email = Handle = ChannelId = "";
            Thumb = null;
            Changed();
            try { await EngineHost.Instance.ResetPlayerAsync(); } catch (Exception) { }
            RaiseAccountChanged();
        }

        // ---- cookies from the sign-in web view ----

        /// <summary>Copies the web view's YouTube cookies into the engine's jar. Returns how many it took.</summary>
        public int ImportFromWebView()
        {
            var manager = new HttpBaseProtocolFilter().CookieManager;
            var jar = EngineHost.Instance.Cookies;
            int count = 0;
            var seen = new HashSet<string>();
            foreach (string site in new[] { "https://www.youtube.com/", "https://m.youtube.com/", "https://music.youtube.com/" })
            {
                foreach (var cookie in manager.GetCookies(new Uri(site)))
                {
                    string domain = (cookie.Domain ?? "").TrimStart('.').ToLowerInvariant();
                    if (domain.Length == 0 || !seen.Add(cookie.Name + "|" + domain + "|" + cookie.Path)) continue;
                    bool hostOnly = !(cookie.Domain ?? "").StartsWith(".") && domain != "youtube.com";
                    jar.Put(new StoredCookie
                    {
                        Name = cookie.Name, Value = cookie.Value, Domain = domain, Path = string.IsNullOrEmpty(cookie.Path) ? "/" : cookie.Path,
                        ExpiresAt = cookie.Expires.HasValue ? cookie.Expires.Value.ToUnixTimeMilliseconds() : DateTimeOffset.UtcNow.AddDays(400).ToUnixTimeMilliseconds(),
                        Persistent = true, Secure = cookie.Secure, HttpOnly = cookie.HttpOnly, HostOnly = hostOnly,
                    });
                    count++;
                }
            }
            if (count > 0) jar.Save();
            return count;
        }

        public static void ClearWebViewCookies()
        {
            try
            {
                var manager = new HttpBaseProtocolFilter().CookieManager;
                foreach (string site in new[] { "https://www.youtube.com/", "https://m.youtube.com/", "https://music.youtube.com/", "https://accounts.google.com/", "https://www.google.com/" })
                    foreach (var cookie in manager.GetCookies(new Uri(site))) manager.DeleteCookie(cookie);
            }
            catch (Exception error) { AppLog.Warn("account", "web view cookies not cleared: " + error.Message); }
        }

        // ---- cookies from a paste or a file ----

        /// <summary>
        /// Takes a browser export in any of the usual shapes (a JSON list, a Netscape cookies.txt, a "Cookie:" header,
        /// a cURL command, or name=value lines) and stores what it finds. Returns the number stored, or 0 when the
        /// text has none of the cookies a YouTube sign-in needs.
        /// </summary>
        public int ImportText(string text)
        {
            var found = ParseCookies(text ?? "");
            if (!found.Any(cookie => SignInCookies.Contains(cookie.Name) && !string.IsNullOrEmpty(cookie.Value))) return 0;
            var jar = EngineHost.Instance.Cookies;
            foreach (var cookie in found) jar.Put(cookie);
            jar.Save();
            return found.Count;
        }

        private static long DefaultExpiry() { return DateTimeOffset.UtcNow.AddDays(400).ToUnixTimeMilliseconds(); }

        private static StoredCookie Make(string name, string value, string domain, string path, long expiresAt, bool secure, bool httpOnly)
        {
            domain = string.IsNullOrEmpty(domain) ? "youtube.com" : domain.Trim().TrimStart('.').ToLowerInvariant();
            if (domain.StartsWith("www.") || domain.StartsWith("m.")) domain = "youtube.com";
            return new StoredCookie
            {
                Name = name.Trim(), Value = value.Trim(), Domain = domain, Path = string.IsNullOrEmpty(path) ? "/" : path,
                ExpiresAt = expiresAt > 0 ? expiresAt : DefaultExpiry(), Persistent = true, Secure = secure, HttpOnly = httpOnly, HostOnly = false,
            };
        }

        public static List<StoredCookie> ParseCookies(string text)
        {
            var result = new List<StoredCookie>();
            text = text.Trim();
            if (text.Length == 0) return result;
            // 1. A JSON export (a list, or an object holding one under "cookies").
            if (text[0] == '[' || text[0] == '{')
            {
                try
                {
                    var token = JToken.Parse(text);
                    var list = token as JArray ?? token["cookies"] as JArray;
                    foreach (var raw in list ?? new JArray())
                    {
                        string name = (string)raw["name"], value = (string)raw["value"];
                        if (string.IsNullOrEmpty(name) || value == null) continue;
                        string domain = (string)raw["domain"];
                        if (!string.IsNullOrEmpty(domain) && !domain.ToLowerInvariant().Contains("youtube.com")) continue;
                        double seconds = (double?)raw["expirationDate"] ?? (double?)raw["expires"] ?? 0;
                        long expires = seconds > 0 ? (long)(seconds * 1000) : (long?)raw["expiresAt"] ?? 0;
                        result.Add(Make(name, value, domain, (string)raw["path"], expires, (bool?)raw["secure"] ?? true, (bool?)raw["httpOnly"] ?? false));
                    }
                    if (result.Count > 0) return result;
                }
                catch (Exception) { }
            }
            // 2. A cURL command or a raw header: take the cookie string out of it.
            var header = Regex.Match(text, @"(?:-H\s+|--header\s+)?['""]?cookie:\s*([^'""\r\n]+)", RegexOptions.IgnoreCase);
            if (!header.Success) header = Regex.Match(text, @"(?:\s-b|--cookie)\s+['""]([^'""]+)['""]");
            if (header.Success)
            {
                foreach (string part in header.Groups[1].Value.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0) result.Add(Make(part.Substring(0, eq), part.Substring(eq + 1), null, "/", 0, true, false));
                }
                if (result.Count > 0) return result;
            }
            foreach (string rawLine in text.Split('\n'))
            {
                string line = rawLine.TrimEnd('\r');
                bool httpOnly = line.StartsWith("#HttpOnly_");
                if (httpOnly) line = line.Substring(10);
                if (line.Trim().Length == 0 || line.StartsWith("#")) continue;
                string[] tabs = line.Split('\t');
                long seconds;
                // 3. Netscape cookies.txt: domain, flag, path, secure, expiry, name, value.
                if (tabs.Length >= 7 && long.TryParse(tabs[4].Trim(), out seconds))
                {
                    if (!tabs[0].ToLowerInvariant().Contains("youtube.com")) continue;
                    result.Add(Make(tabs[5], tabs[6], tabs[0], tabs[2], seconds > 0 ? seconds * 1000 : 0, tabs[3].Trim().ToUpperInvariant() == "TRUE", httpOnly));
                    continue;
                }
                // 4. The browser's developer-tools table copied as text: name, value, domain, path, ...
                if (tabs.Length >= 4 && tabs[2].Contains("."))
                {
                    if (!tabs[2].ToLowerInvariant().Contains("youtube.com")) continue;
                    result.Add(Make(tabs[0], tabs[1], tabs[2], tabs[3], 0, true, false));
                    continue;
                }
                // 5. name=value, one per line or separated by semicolons.
                foreach (string part in line.Split(';'))
                {
                    int eq = part.IndexOf('=');
                    if (eq > 0 && !part.Substring(0, eq).Trim().Contains(" ")) result.Add(Make(part.Substring(0, eq), part.Substring(eq + 1), null, "/", 0, true, false));
                }
            }
            return result;
        }
    }
}
