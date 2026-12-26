// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YMusic.Core.Host
{
    public sealed class StoredCookie
    {
        public string Name;
        public string Value;
        public string Domain;
        public string Path = "/";
        public long ExpiresAt = long.MaxValue;
        public bool Persistent;
        public bool Secure;
        public bool HttpOnly;
        public bool HostOnly;
    }

    /// <summary>
    /// The cookie store the bundle reads and writes over "cookie/get" / "cookie/set" (RFC 6265
    /// matching). The sign-in WebView feeds it too, so scraping and playback share one identity.
    /// Saved in the same document shape as the desktop app's cookie file.
    /// </summary>
    public sealed class CookieJar
    {
        private readonly object gate = new object();
        private readonly List<StoredCookie> cookies = new List<StoredCookie>();
        private readonly Action<string> persist;

        public CookieJar(string saved, Action<string> persist)
        {
            this.persist = persist;
            if (!string.IsNullOrEmpty(saved)) Load(saved);
        }

        public event Action Changed;

        private static long NowMs()
        {
            return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        }

        public List<KeyValuePair<string, string>> LoadForRequest(Uri url)
        {
            string host = url.Host.ToLowerInvariant();
            string path = string.IsNullOrEmpty(url.AbsolutePath) ? "/" : url.AbsolutePath;
            bool secure = url.Scheme == "https";
            long now = NowMs();
            lock (gate)
            {
                return cookies
                    .Where(c => c.ExpiresAt > now && (!c.Secure || secure) && DomainMatches(c, host) && PathMatches(c.Path, path))
                    .OrderByDescending(c => c.Path.Length)
                    .Select(c => new KeyValuePair<string, string>(c.Name, c.Value))
                    .ToList();
            }
        }

        public void SaveFromResponse(Uri url, IEnumerable<string> setCookies)
        {
            bool changed = false;
            lock (gate)
            {
                foreach (var header in setCookies)
                {
                    var cookie = Parse(url, header);
                    if (cookie == null) continue;
                    Store(cookie);
                    changed = true;
                }
            }
            if (changed) Save();
        }

        /// <summary>Stores one cookie as given (the sign-in WebView's cookies).</summary>
        public void Put(StoredCookie cookie)
        {
            lock (gate) Store(cookie);
        }

        public void Clear()
        {
            lock (gate) cookies.Clear();
            Save();
        }

        public bool Has(string host, string name)
        {
            long now = NowMs();
            lock (gate) return cookies.Any(c => c.Name == name && c.ExpiresAt > now && DomainMatches(c, host));
        }

        private void Store(StoredCookie cookie)
        {
            cookies.RemoveAll(c => c.Name == cookie.Name && c.Domain == cookie.Domain && c.Path == cookie.Path);
            if (cookie.ExpiresAt > NowMs()) cookies.Add(cookie);
        }

        private static bool DomainMatches(StoredCookie cookie, string host)
        {
            if (host == cookie.Domain) return true;
            if (cookie.HostOnly) return false;
            return host.EndsWith("." + cookie.Domain, StringComparison.Ordinal);
        }

        private static bool PathMatches(string cookiePath, string requestPath)
        {
            if (requestPath == cookiePath) return true;
            if (!requestPath.StartsWith(cookiePath, StringComparison.Ordinal)) return false;
            return cookiePath.EndsWith("/", StringComparison.Ordinal) || requestPath[cookiePath.Length] == '/';
        }

        private static StoredCookie Parse(Uri url, string header)
        {
            if (string.IsNullOrEmpty(header)) return null;
            var parts = header.Split(';');
            int eq = parts[0].IndexOf('=');
            if (eq <= 0) return null;
            var cookie = new StoredCookie
            {
                Name = parts[0].Substring(0, eq).Trim(),
                Value = parts[0].Substring(eq + 1).Trim(),
                Domain = url.Host.ToLowerInvariant(),
                HostOnly = true,
                Path = DefaultPath(url),
            };
            if (cookie.Name.Length == 0) return null;
            long? maxAge = null;
            long? expires = null;
            for (int i = 1; i < parts.Length; i++)
            {
                var attribute = parts[i];
                int at = attribute.IndexOf('=');
                string key = (at < 0 ? attribute : attribute.Substring(0, at)).Trim().ToLowerInvariant();
                string value = at < 0 ? "" : attribute.Substring(at + 1).Trim();
                switch (key)
                {
                    case "domain":
                        var domain = value.TrimStart('.').ToLowerInvariant();
                        if (domain.Length == 0) break;
                        string host = url.Host.ToLowerInvariant();
                        if (host != domain && !host.EndsWith("." + domain, StringComparison.Ordinal)) return null;
                        cookie.Domain = domain;
                        cookie.HostOnly = false;
                        break;
                    case "path":
                        if (value.StartsWith("/", StringComparison.Ordinal)) cookie.Path = value;
                        break;
                    case "max-age":
                        long seconds;
                        if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out seconds))
                            maxAge = seconds <= 0 ? 0 : NowMs() + Math.Min(seconds, 400L * 86400) * 1000;
                        break;
                    case "expires":
                        DateTimeOffset when;
                        if (DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture,
                                DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces, out when))
                            expires = when.ToUnixTimeMilliseconds();
                        break;
                    case "secure": cookie.Secure = true; break;
                    case "httponly": cookie.HttpOnly = true; break;
                }
            }
            if (maxAge.HasValue) { cookie.ExpiresAt = maxAge.Value; cookie.Persistent = true; }
            else if (expires.HasValue) { cookie.ExpiresAt = expires.Value; cookie.Persistent = true; }
            return cookie;
        }

        private static string DefaultPath(Uri url)
        {
            var path = url.AbsolutePath;
            int slash = path.LastIndexOf('/');
            return slash <= 0 ? "/" : path.Substring(0, slash);
        }

        private void Load(string saved)
        {
            try
            {
                var entries = JObject.Parse(saved)["cookies"] as JArray;
                if (entries == null) return;
                foreach (var entry in entries)
                {
                    var cookie = new StoredCookie
                    {
                        Name = (string)entry["name"],
                        Value = (string)entry["value"] ?? "",
                        Domain = (string)entry["domain"],
                        Path = (string)entry["path"] ?? "/",
                        ExpiresAt = (long?)entry["expiresAt"] ?? 0,
                        Persistent = true,
                        Secure = (bool?)entry["secure"] ?? false,
                        HttpOnly = (bool?)entry["httpOnly"] ?? false,
                        HostOnly = (bool?)entry["hostOnly"] ?? false,
                    };
                    if (!string.IsNullOrEmpty(cookie.Name) && !string.IsNullOrEmpty(cookie.Domain)) Store(cookie);
                }
            }
            catch (JsonException) { }
        }

        public void Save()
        {
            string document;
            long now = NowMs();
            lock (gate)
            {
                var entries = new JArray();
                foreach (var c in cookies)
                {
                    if (!c.Persistent || c.ExpiresAt <= now) continue;
                    entries.Add(new JObject
                    {
                        ["name"] = c.Name,
                        ["value"] = c.Value,
                        ["expiresAt"] = c.ExpiresAt,
                        ["domain"] = c.Domain,
                        ["path"] = c.Path,
                        ["secure"] = c.Secure,
                        ["httpOnly"] = c.HttpOnly,
                        ["hostOnly"] = c.HostOnly,
                    });
                }
                document = new JObject { ["cookies"] = entries }.ToString(Formatting.None);
            }
            if (persist != null) persist(document);
            var changed = Changed;
            if (changed != null) changed();
        }
    }
}
