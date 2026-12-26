// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The bundle's scoped blob cache ("cache/get|put|delete|list"). Unbounded here: eviction is the
// bundle's. One index file per scope, value blobs beside it.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;

namespace YMusic.Core.Host
{
    public sealed class CacheMeta
    {
        public string Key;
        public long Size;
        public long UpdatedAt;
        public long LastUsed;
        public Dictionary<string, string> Custom = new Dictionary<string, string>();

        public JObject ToJson(bool? hit)
        {
            var body = new JObject();
            if (hit.HasValue) body["hit"] = hit.Value;
            body["key"] = Key;
            body["size"] = Size;
            body["updatedAt"] = UpdatedAt;
            body["lastUsed"] = LastUsed;
            var custom = new JObject();
            foreach (var entry in Custom) custom[entry.Key] = entry.Value;
            body["meta"] = custom;
            return body;
        }
    }

    public sealed class DiskCacheStore
    {
        private readonly string directory;
        private readonly object gate = new object();
        private readonly Dictionary<string, Dictionary<string, CacheMeta>> scopes = new Dictionary<string, Dictionary<string, CacheMeta>>();
        private readonly Dictionary<string, long> turns = new Dictionary<string, long>();
        private long lastTicket;

        public DiskCacheStore(string directory)
        {
            this.directory = directory;
            Directory.CreateDirectory(directory);
        }

        private static long NowMs() { return DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); }

        private static string Hash(string text)
        {
            using (var sha = SHA256.Create())
            {
                var digest = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
                var hex = new StringBuilder(digest.Length * 2);
                foreach (byte b in digest) hex.Append(b.ToString("x2"));
                return hex.ToString();
            }
        }

        private string IndexPath(string scope) { return Path.Combine(directory, Hash(scope) + ".idx"); }

        private string BlobPath(string scope, string key) { return Path.Combine(directory, Hash(scope + "\n" + key) + ".v"); }

        private Dictionary<string, CacheMeta> Scope(string scope)
        {
            Dictionary<string, CacheMeta> entries;
            if (scopes.TryGetValue(scope, out entries)) return entries;
            entries = new Dictionary<string, CacheMeta>();
            var path = IndexPath(scope);
            if (File.Exists(path))
            {
                try
                {
                    foreach (var item in JArray.Parse(File.ReadAllText(path)))
                    {
                        var meta = new CacheMeta
                        {
                            Key = (string)item["key"],
                            Size = (long)item["size"],
                            UpdatedAt = (long)item["updatedAt"],
                            LastUsed = (long)item["lastUsed"],
                        };
                        var custom = item["meta"] as JObject;
                        if (custom != null)
                        {
                            foreach (var property in custom.Properties()) meta.Custom[property.Name] = (string)property.Value;
                        }
                        if (meta.Key != null && File.Exists(BlobPath(scope, meta.Key))) entries[meta.Key] = meta;
                    }
                }
                catch (Exception) { entries.Clear(); }
            }
            scopes[scope] = entries;
            return entries;
        }

        private void SaveIndex(string scope)
        {
            var list = new JArray();
            foreach (var meta in scopes[scope].Values) list.Add(meta.ToJson(null));
            var path = IndexPath(scope);
            var staged = path + ".tmp";
            File.WriteAllText(staged, list.ToString(Formatting.None));
            if (File.Exists(path)) File.Delete(path);
            File.Move(staged, path);
        }

        public CacheMeta Get(string scope, string key, out string blobPath)
        {
            lock (gate)
            {
                CacheMeta meta;
                blobPath = BlobPath(scope, key);
                if (!Scope(scope).TryGetValue(key, out meta) || !File.Exists(blobPath)) return null;
                meta.LastUsed = NowMs();
                SaveIndex(scope);
                return meta;
            }
        }

        public List<CacheMeta> List(string scope)
        {
            lock (gate) return new List<CacheMeta>(Scope(scope).Values);
        }

        public void Delete(string scope, string key)
        {
            lock (gate)
            {
                turns[scope + "\n" + key] = ++lastTicket;
                if (Scope(scope).Remove(key)) SaveIndex(scope);
                var blob = BlobPath(scope, key);
                if (File.Exists(blob)) File.Delete(blob);
            }
        }

        /// <summary>A ticket for one put: the last put or delete of a key to start wins.</summary>
        public long BeginPut(string scope, string key, out string stagedPath)
        {
            lock (gate)
            {
                long ticket = ++lastTicket;
                turns[scope + "\n" + key] = ticket;
                stagedPath = BlobPath(scope, key) + "." + ticket + ".tmp";
                return ticket;
            }
        }

        public CacheMeta CommitPut(string scope, string key, long ticket, string stagedPath, Dictionary<string, string> custom)
        {
            lock (gate)
            {
                long latest;
                if (!turns.TryGetValue(scope + "\n" + key, out latest) || latest != ticket)
                {
                    File.Delete(stagedPath);
                    throw new CodedException(new WireError("W20011", "cache put " + key + " superseded by a newer put/delete"));
                }
                var blob = BlobPath(scope, key);
                if (File.Exists(blob)) File.Delete(blob);
                File.Move(stagedPath, blob);
                long now = NowMs();
                var meta = new CacheMeta { Key = key, Size = new FileInfo(blob).Length, UpdatedAt = now, LastUsed = now, Custom = custom };
                Scope(scope)[key] = meta;
                SaveIndex(scope);
                return meta;
            }
        }
    }

    internal static class CacheProtocol
    {
        private const string RequestCode = "W20008";
        private const string FailureCode = "W20009";

        public static void Install(JsRuntime runtime, DiskCacheStore store, HostLog log)
        {
            runtime.OnAccept("cache/get", pipe => Serve.Run(pipe, log, "cache/get", RequestCode, FailureCode, async request =>
            {
                string scope = request.RequiredString("scope"), key = request.RequiredString("key");
                string path;
                var meta = store.Get(scope, key, out path);
                if (meta == null)
                {
                    await request.SendJsonAsync(new JObject { ["hit"] = false }).ConfigureAwait(false);
                    return;
                }
                await request.SendJsonAsync(meta.ToJson(true)).ConfigureAwait(false);
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    var buffer = new byte[32 * 1024];
                    int read;
                    while ((read = await file.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false)) > 0)
                        await request.Pipe.SendAsync(buffer, 0, read).ConfigureAwait(false);
                }
            }));

            runtime.OnAccept("cache/put", pipe => Serve.Run(pipe, log, "cache/put", RequestCode, FailureCode, async request =>
            {
                string scope = request.RequiredString("scope"), key = request.RequiredString("key");
                var custom = new Dictionary<string, string>();
                var given = request.Head["meta"] as JObject;
                if (given != null)
                {
                    foreach (var property in given.Properties())
                    {
                        if (property.Value.Type == JTokenType.String) custom[property.Name] = (string)property.Value;
                    }
                }
                var idle = request.Head["idleTimeoutMs"];
                int idleMs = idle != null && idle.Type == JTokenType.Integer ? (int)Math.Min(int.MaxValue, (long)idle) : 30000;
                string staged;
                long ticket = store.BeginPut(scope, key, out staged);
                bool complete = false;
                try
                {
                    using (var file = new FileStream(staged, FileMode.Create, FileAccess.Write, FileShare.None))
                    {
                        if (request.Trailing.Length > 0) await file.WriteAsync(request.Trailing, 0, request.Trailing.Length).ConfigureAwait(false);
                        while (true)
                        {
                            var receive = request.Pipe.ReceiveAsync(JsRuntime.PipeCap);
                            if (idleMs > 0 && await Task.WhenAny(receive, Task.Delay(idleMs)).ConfigureAwait(false) != receive)
                                throw new CodedException(new WireError("W20010", "cache put body idle for " + idleMs + "ms"));
                            var chunk = await receive.ConfigureAwait(false);
                            if (chunk == null) break;
                            await file.WriteAsync(chunk, 0, chunk.Length).ConfigureAwait(false);
                        }
                    }
                    complete = true;
                }
                finally
                {
                    if (!complete && File.Exists(staged)) File.Delete(staged);
                }
                var meta = store.CommitPut(scope, key, ticket, staged, custom);
                await request.SendJsonAsync(meta.ToJson(null)).ConfigureAwait(false);
            }));

            runtime.OnAccept("cache/delete", pipe => Serve.Run(pipe, log, "cache/delete", RequestCode, FailureCode, request =>
            {
                store.Delete(request.RequiredString("scope"), request.RequiredString("key"));
                return Task.FromResult(true);
            }));

            runtime.OnAccept("cache/list", pipe => Serve.Run(pipe, log, "cache/list", RequestCode, FailureCode, async request =>
            {
                var list = new JArray();
                foreach (var meta in store.List(request.RequiredString("scope"))) list.Add(meta.ToJson(null));
                await request.SendJsonAsync(list).ConfigureAwait(false);
            }));
        }
    }
}
