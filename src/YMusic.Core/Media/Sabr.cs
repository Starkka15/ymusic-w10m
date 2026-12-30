// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// YouTube's SABR download session, ported from upstream's yt-media (SabrSession.kt, SabrProto.kt, Ump.kt,
// Proto.kt): POST a protobuf describing what the client has, get back UMP parts carrying the next segments.
// The bytes written per format are its contiguous stream, the same as the progressive file.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using YMusic.Core.Host;

namespace YMusic.Core.Media
{
    // ---- protobuf, just enough ----

    public sealed class ProtoWriter
    {
        private readonly MemoryStream stream = new MemoryStream();

        private void Raw(ulong value)
        {
            while (value >= 0x80) { stream.WriteByte((byte)(value | 0x80)); value >>= 7; }
            stream.WriteByte((byte)value);
        }

        public ProtoWriter Varint(int field, long? value)
        {
            if (value == null) return this;
            Raw((ulong)field << 3);
            Raw((ulong)value.Value);
            return this;
        }

        public ProtoWriter Bytes(int field, byte[] value)
        {
            if (value == null) return this;
            Raw(((ulong)field << 3) | 2);
            Raw((ulong)value.Length);
            stream.Write(value, 0, value.Length);
            return this;
        }

        public ProtoWriter String(int field, string value) { return value == null ? this : Bytes(field, Encoding.UTF8.GetBytes(value)); }
        public ProtoWriter Message(int field, ProtoWriter value) { return value == null ? this : Bytes(field, value.ToArray()); }
        public byte[] ToArray() { return stream.ToArray(); }
    }

    public sealed class ProtoField
    {
        public int Number;
        public int Wire;
        public long Value;          // varint, fixed32, fixed64
        public byte[] Payload;      // length-delimited
    }

    public static class Proto
    {
        public static List<ProtoField> Read(byte[] data)
        {
            var fields = new List<ProtoField>();
            int at = 0;
            while (at < data.Length)
            {
                ulong key = Varint(data, ref at);
                var field = new ProtoField { Number = (int)(key >> 3), Wire = (int)(key & 7) };
                switch (field.Wire)
                {
                    case 0: field.Value = (long)Varint(data, ref at); break;
                    case 1: if (at + 8 > data.Length) throw new IOException("protobuf: truncated fixed64"); field.Value = BitConverter.ToInt64(data, at); at += 8; break;
                    case 5: if (at + 4 > data.Length) throw new IOException("protobuf: truncated fixed32"); field.Value = BitConverter.ToInt32(data, at); at += 4; break;
                    case 2:
                        int length = (int)Varint(data, ref at);
                        if (length < 0 || at + length > data.Length) throw new IOException("protobuf: truncated field");
                        field.Payload = new byte[length];
                        Buffer.BlockCopy(data, at, field.Payload, 0, length);
                        at += length;
                        break;
                    default: throw new IOException("protobuf: wire type " + field.Wire);
                }
                fields.Add(field);
            }
            return fields;
        }

        private static ulong Varint(byte[] data, ref int at)
        {
            ulong value = 0;
            int shift = 0;
            while (true)
            {
                if (at >= data.Length || shift > 63) throw new IOException("protobuf: bad varint");
                byte b = data[at++];
                value |= (ulong)(b & 0x7F) << shift;
                if (b < 0x80) return value;
                shift += 7;
            }
        }

        public static long? VarintOf(this List<ProtoField> fields, int number)
        {
            foreach (var field in fields) if (field.Number == number && field.Wire == 0) return field.Value;
            return null;
        }

        public static byte[] BytesOf(this List<ProtoField> fields, int number)
        {
            foreach (var field in fields) if (field.Number == number && field.Wire == 2) return field.Payload;
            return null;
        }

        public static string StringOf(this List<ProtoField> fields, int number)
        {
            var bytes = fields.BytesOf(number);
            return bytes == null ? null : Encoding.UTF8.GetString(bytes, 0, bytes.Length);
        }
    }

    // ---- what a download needs to know ----

    /// <summary>One entry of the player response's streamingData.adaptiveFormats.</summary>
    public sealed class SabrFormat
    {
        public int Itag;
        public long Lmt;
        public string Xtags;
        public string MimeType = "";
        public long ContentLength;
        public int Height;
        public string AudioTrackId;
        public bool? AudioIsDefault;
        public bool IsDrc, IsVb;

        public bool IsVideo { get { return MimeType.StartsWith("video"); } }
        public bool IsAudio { get { return MimeType.StartsWith("audio"); } }
        public string Key { get { return Itag + "_" + Lmt; } }

        public static SabrFormat From(JToken raw)
        {
            long lmt, length;
            long.TryParse((string)raw["lastModified"] ?? "0", out lmt);
            long.TryParse((string)raw["contentLength"] ?? "0", out length);
            var track = raw["audioTrack"] as JObject;
            return new SabrFormat
            {
                Itag = (int?)raw["itag"] ?? 0, Lmt = lmt, Xtags = (string)raw["xtags"], MimeType = (string)raw["mimeType"] ?? "", ContentLength = length,
                Height = (int?)raw["height"] ?? 0, AudioTrackId = track != null ? (string)track["id"] : null,
                AudioIsDefault = track != null ? (bool?)track["audioIsDefault"] : null,
                IsDrc = (bool?)raw["isDrc"] ?? false, IsVb = (bool?)raw["isVb"] ?? false,
            };
        }

        public ProtoWriter Id() { return new ProtoWriter().Varint(1, Itag).Varint(2, Lmt).String(3, Xtags ?? ""); }
    }

    public sealed class SabrSpec
    {
        public string VideoId;
        public string Url;
        public byte[] UstreamerConfig;
        public byte[] PoToken;
        public int ClientName = 1;
        public string ClientVersion;
        public string UserAgent;
        public string Title = "", Author = "";
        public List<SabrFormat> Formats = new List<SabrFormat>();

        /// <summary>From the engine's player/playerResponse answer and the token from player/mintPo.</summary>
        public static SabrSpec From(string videoId, JToken response, string poTokenBase64)
        {
            var streaming = response["streamingData"] as JObject;
            if (streaming == null) throw new IOException("YouTube sent no streams for this video.");
            string url = (string)streaming["serverAbrStreamingUrl"];
            if (string.IsNullOrEmpty(url)) throw new IOException("This video has no stream this app can download.");
            string config = (string)response["videoPlaybackUstreamerConfig"];
            if (string.IsNullOrEmpty(config)) throw new IOException("The player response is missing its streaming config.");
            var details = response["videoDetails"] as JObject;
            var spec = new SabrSpec
            {
                VideoId = videoId, Url = url, UstreamerConfig = Base64(config), PoToken = string.IsNullOrWhiteSpace(poTokenBase64) ? null : Base64(poTokenBase64),
                ClientName = (int?)response["clientNameId"] ?? 1, ClientVersion = (string)response["clientVersion"], UserAgent = (string)response["userAgent"],
                Title = details != null ? (string)details["title"] ?? "" : "", Author = details != null ? (string)details["author"] ?? "" : "",
            };
            foreach (var format in streaming["adaptiveFormats"] as JArray ?? new JArray()) spec.Formats.Add(SabrFormat.From(format));
            return spec;
        }

        // YouTube's tokens come in the URL-safe alphabet, sometimes without padding.
        public static byte[] Base64(string text)
        {
            text = text.Trim().Replace('-', '+').Replace('_', '/').Replace("%3D", "=");
            while (text.Length % 4 != 0) text += "=";
            return Convert.FromBase64String(text);
        }

        /// <summary>
        /// The audio stream of a codec ("mp4a" or "opus"): the original-language, non-leveled track, and of those the
        /// one at <paramref name="tier"/> (0 smallest, 1 middle, 2 largest), as upstream's save/medium/best.
        /// </summary>
        public SabrFormat PickAudio(string codec, int tier)
        {
            var all = Formats.Where(format => format.IsAudio && format.MimeType.Contains(codec) && format.ContentLength > 0).ToList();
            var plain = all.Where(format => !format.IsDrc && !format.IsVb).ToList();
            if (plain.Count > 0) all = plain;
            var original = all.Where(format => format.AudioIsDefault != false).ToList();
            if (original.Count > 0) all = original;
            all = all.OrderBy(format => format.ContentLength).ToList();
            if (all.Count == 0) return null;
            return tier <= 0 ? all[0] : tier == 1 ? all[all.Count / 2] : all[all.Count - 1];
        }
    }

    public sealed class SabrPoTokenInvalidException : IOException
    {
        public SabrPoTokenInvalidException() : base("YouTube rejected this session's token.") { }
    }

    public sealed class SabrAttestationPendingException : IOException
    {
        public SabrAttestationPendingException() : base("YouTube held the media back while it checked this session.") { }
    }

    /// <summary>One audio download. Not reusable.</summary>
    public sealed class SabrSession
    {
        private const int MediaHeader = 20, MediaData = 21, MediaEnd = 22, NextRequestPolicy = 35, SabrRedirect = 43, SabrError = 44,
            SabrContextUpdate = 57, StreamProtectionStatus = 58;
        private const int MaxEmptyRounds = 3;
        private const string CpnAlphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

        private sealed class Segment
        {
            public int HeaderId, Itag, Index;
            public long Lmt, StartRange, ContentLength, DataOffset;
            public long? StartMs, DurationMs;
            public string Xtags;
            public bool IsInit;
            // while its data arrives
            public long TotalRead;
            public bool Writing, BeyondFileEnd;

            public string Key { get { return Itag + "_" + Lmt; } }
        }

        private readonly Random random = new Random();
        private readonly Action<string> log;
        private readonly string cpn;
        private int rn;
        private byte[] playbackCookie = new byte[0];
        private readonly Dictionary<int, ProtoWriter> contextUpdates = new Dictionary<int, ProtoWriter>();
        private bool poTokenValid = true;
        private Segment cursor;      // the last segment the file holds completely

        /// <summary>
        /// Where the file stands, to carry on from later: the last whole segment and the byte it ends at.
        /// Null before the first segment is complete.
        /// </summary>
        public string SaveCursor()
        {
            var at = cursor;
            if (at == null || at.IsInit) return null;
            long length = at.ContentLength > 0 ? at.ContentLength : at.DataOffset + at.TotalRead;
            return string.Join("|", at.Itag, at.Lmt, at.Index, at.StartMs ?? 0, at.DurationMs ?? 0, at.StartRange + length, Uri.EscapeDataString(at.Xtags ?? ""));
        }

        /// <summary>
        /// Picks up a saved download: true when <paramref name="saved"/> belongs to this format and the file
        /// holds at least that much; the file is then cut back to the end of its last whole segment.
        /// </summary>
        public bool RestoreCursor(string saved, SabrFormat audio, Stream file)
        {
            try
            {
                string[] parts = (saved ?? "").Split('|');
                if (parts.Length != 7) return false;
                var at = new Segment
                {
                    Itag = int.Parse(parts[0]), Lmt = long.Parse(parts[1]), Index = int.Parse(parts[2]),
                    StartMs = long.Parse(parts[3]), DurationMs = long.Parse(parts[4]), Xtags = Uri.UnescapeDataString(parts[6]),
                };
                long end = long.Parse(parts[5]);
                if (at.Key != audio.Key || end <= 0 || file.Length < end || end > audio.ContentLength) return false;
                at.StartRange = 0;
                at.ContentLength = end;
                file.SetLength(end);
                cursor = at;
                return true;
            }
            catch (Exception) { return false; }
        }

        public SabrSession(Action<string> log)
        {
            this.log = log ?? (message => { });
            var text = new StringBuilder(16);
            for (int i = 0; i < 16; i++) text.Append(CpnAlphabet[random.Next(CpnAlphabet.Length)]);
            cpn = text.ToString();
        }

        private static string SetQuery(string url, string key, string value)
        {
            int q = url.IndexOf('?');
            if (q < 0) return url + "?" + key + "=" + value;
            var kept = url.Substring(q + 1).Split('&').Where(part => part.Length > 0 && part.Split('=')[0] != key).ToList();
            kept.Add(key + "=" + value);
            return url.Substring(0, q) + "?" + string.Join("&", kept);
        }

        private static string HttpsOnly(string url) { return url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? "https://" + url.Substring(7) : url; }

        /// <summary>
        /// Downloads <paramref name="audio"/> into <paramref name="file"/>, which must be empty and seekable-for-length.
        /// <paramref name="progress"/> gets (bytes so far, total).
        /// </summary>
        public async Task DownloadAsync(IHttpBackend http, SabrSpec spec, SabrFormat audio, Stream file, Action<long, long> progress, CancellationToken cancel)
        {
            var started = DateTime.UtcNow;
            string url = SetQuery(spec.Url, "alr", "yes");
            // A video format must be offered even for audio alone, or the request fails.
            var video = spec.Formats.LastOrDefault(format => format.IsVideo);
            int empty = 0;
            int? lastProtection = null;
            string lastError = null;
            if (progress != null) progress(file.Length, audio.ContentLength);
            while (file.Length < audio.ContentLength)
            {
                cancel.ThrowIfCancellationRequested();
                if (empty > MaxEmptyRounds)
                {
                    if (!poTokenValid) throw new SabrPoTokenInvalidException();
                    if (lastProtection == 2) throw new SabrAttestationPendingException();
                    throw new IOException("The download stalled (" + lastError + ").");
                }
                byte[] body = Request(spec, audio, video, (int)(DateTime.UtcNow - started).TotalMilliseconds);
                var request = new HttpSpec { Method = "POST", Url = new Uri(SetQuery(SetQuery(url, "cpn", cpn), "rn", (++rn).ToString())), FollowRedirects = false, Body = body };
                if (!string.IsNullOrEmpty(spec.UserAgent)) request.Headers.Add(new KeyValuePair<string, string>("user-agent", spec.UserAgent));
                request.Headers.Add(new KeyValuePair<string, string>("content-type", "application/x-protobuf"));
                int completed = 0, backoff = 0;
                string redirect = null;
                using (var answer = await http.SendAsync(request, cancel).ConfigureAwait(false))
                {
                    if (answer.Status >= 300 && answer.Status < 400)
                    {
                        string location = answer.Headers.Where(header => string.Equals(header.Key, "location", StringComparison.OrdinalIgnoreCase)).Select(header => header.Value).FirstOrDefault();
                        if (location == null || !location.Contains("/videoplayback")) throw new IOException("YouTube redirected the download somewhere unexpected.");
                        url = HttpsOnly(location);
                        continue;
                    }
                    if (answer.Status < 200 || answer.Status >= 300) throw new IOException("YouTube answered " + answer.Status + " to the download.");
                    var reader = new UmpReader(answer.Body);
                    var open = new Dictionary<int, Segment>();
                    while (true)
                    {
                        long partId = await reader.VarintAsync(cancel, true).ConfigureAwait(false);
                        if (partId < 0) break;
                        long size = await reader.VarintAsync(cancel, false).ConfigureAwait(false);
                        if (partId == SabrError)
                        {
                            var fields = Proto.Read(await reader.BytesAsync(size, cancel).ConfigureAwait(false));
                            throw new IOException("YouTube refused the download: " + (fields.StringOf(1) ?? "no reason given"));
                        }
                        else if (partId == SabrRedirect)
                        {
                            redirect = Proto.Read(await reader.BytesAsync(size, cancel).ConfigureAwait(false)).StringOf(1);
                            if (redirect == null || !redirect.Contains("/videoplayback")) throw new IOException("YouTube redirected the download somewhere unexpected.");
                            redirect = HttpsOnly(redirect);
                            break;
                        }
                        else if (partId == MediaHeader)
                        {
                            var fields = Proto.Read(await reader.BytesAsync(size, cancel).ConfigureAwait(false));
                            var segment = new Segment
                            {
                                HeaderId = (int)(fields.VarintOf(1) ?? 0), Itag = (int)(fields.VarintOf(3) ?? 0), Lmt = fields.VarintOf(4) ?? 0, Xtags = fields.StringOf(5),
                                StartRange = fields.VarintOf(6) ?? 0, IsInit = fields.VarintOf(8) == 1, Index = (int)(fields.VarintOf(9) ?? 0),
                                StartMs = fields.VarintOf(11), DurationMs = fields.VarintOf(12), ContentLength = fields.VarintOf(14) ?? 0, DataOffset = fields.VarintOf(17) ?? 0,
                            };
                            if (segment.Key != audio.Key) throw new IOException("YouTube sent a stream that was not asked for (itag " + segment.Itag + ").");
                            open[segment.HeaderId] = segment;
                        }
                        else if (partId == MediaData)
                        {
                            int headerId = await reader.ByteAsync(cancel).ConfigureAwait(false);
                            Segment segment;
                            if (!open.TryGetValue(headerId, out segment)) throw new IOException("Media arrived without its header.");
                            long dataSize = size - 1;
                            await WriteAsync(reader, segment, dataSize, file, cancel).ConfigureAwait(false);
                            segment.TotalRead += dataSize;
                            if (progress != null) progress(file.Length, audio.ContentLength);
                        }
                        else if (partId == MediaEnd)
                        {
                            int headerId = await reader.ByteAsync(cancel).ConfigureAwait(false);
                            Segment segment;
                            if (!open.TryGetValue(headerId, out segment)) throw new IOException("A segment ended without its header.");
                            open.Remove(headerId);
                            long length = segment.ContentLength > 0 ? segment.ContentLength : segment.DataOffset + segment.TotalRead;
                            bool whole = !segment.BeyondFileEnd && file.Length >= segment.StartRange + length;
                            if (whole && segment.Index - 1 == (cursor != null ? cursor.Index : -1))
                            {
                                cursor = segment;
                                completed++;
                            }
                        }
                        else if (partId == NextRequestPolicy)
                        {
                            var fields = Proto.Read(await reader.BytesAsync(size, cancel).ConfigureAwait(false));
                            var cookie = fields.BytesOf(7);
                            if (cookie != null) playbackCookie = cookie;
                            backoff = (int)(fields.VarintOf(4) ?? 0);
                        }
                        else if (partId == StreamProtectionStatus)
                        {
                            byte[] payload = await reader.BytesAsync(size, cancel).ConfigureAwait(false);
                            try
                            {
                                int? status = (int?)Proto.Read(payload).VarintOf(1);
                                lastProtection = status;
                                // 1 = fine, 2 = still being checked (a verdict follows), 3 = token refused.
                                if (status != null && status != 2) poTokenValid = status != 3;
                            }
                            catch (IOException) { }
                        }
                        else if (partId == SabrContextUpdate)
                        {
                            byte[] payload = await reader.BytesAsync(size, cancel).ConfigureAwait(false);
                            try
                            {
                                var fields = Proto.Read(payload);
                                long? type = fields.VarintOf(1);
                                byte[] value = fields.BytesOf(3);
                                // It goes back in the next request with the value as field 2.
                                if (type != null && value != null) contextUpdates[(int)type.Value] = new ProtoWriter().Varint(1, type).Bytes(2, value);
                            }
                            catch (IOException) { log("sabr: a context update could not be read and was dropped"); }
                        }
                        else await reader.SkipAsync(size, cancel).ConfigureAwait(false);
                    }
                }
                if (redirect != null) { url = redirect; continue; }
                log("sabr: rn=" + rn + " completed=" + completed + " seg=" + (cursor != null ? cursor.Index : -1) + " bytes=" + file.Length + "/" + audio.ContentLength
                    + " backoff=" + backoff + " protection=" + lastProtection);
                if (file.Length >= audio.ContentLength) break;
                if (completed == 0)
                {
                    empty++;
                    lastError = "no new audio in the last answer";
                    await Task.Delay(Math.Max(backoff, 3000), cancel).ConfigureAwait(false);
                }
                else empty = 0;
            }
            await file.FlushAsync(cancel).ConfigureAwait(false);
            if (progress != null) progress(file.Length, audio.ContentLength);
        }

        // One MEDIA_DATA chunk: the part the file does not have yet is appended, the rest skipped.
        private static async Task WriteAsync(UmpReader reader, Segment segment, long dataSize, Stream file, CancellationToken cancel)
        {
            if (segment.Writing) { await reader.CopyAsync(file, dataSize, cancel).ConfigureAwait(false); return; }
            if (segment.BeyondFileEnd) { await reader.SkipAsync(dataSize, cancel).ConfigureAwait(false); return; }
            long fileEnd = file.Length;
            long partStart = segment.StartRange + segment.DataOffset + segment.TotalRead;
            long partEnd = partStart + dataSize;
            if (fileEnd >= partStart && fileEnd < partEnd)
            {
                long skips = fileEnd - partStart;
                if (skips > 0) await reader.SkipAsync(skips, cancel).ConfigureAwait(false);
                segment.Writing = true;
                file.Seek(0, SeekOrigin.End);
                await reader.CopyAsync(file, dataSize - skips, cancel).ConfigureAwait(false);
            }
            else
            {
                if (fileEnd < partStart) segment.BeyondFileEnd = true;
                await reader.SkipAsync(dataSize, cancel).ConfigureAwait(false);
            }
        }

        private byte[] Request(SabrSpec spec, SabrFormat audio, SabrFormat video, int elapsedMs)
        {
            ProtoWriter buffered = null;
            long playerTime = 0;
            if (cursor != null && !cursor.IsInit)
            {
                long end = (cursor.StartMs ?? 0) + (cursor.DurationMs ?? 0);
                buffered = new ProtoWriter()
                    .Message(1, new ProtoWriter().Varint(1, cursor.Itag).Varint(2, cursor.Lmt).String(3, cursor.Xtags ?? ""))
                    .Varint(2, 0).Varint(3, end).Varint(4, 1).Varint(5, cursor.Index);
                playerTime = end;
            }
            int sinceSeek = random.Next(50) + 1;      // must be above zero
            var state = new ProtoWriter()
                .Varint(28, playerTime)
                .Varint(40, 1)                          // audio only: the server sends no video segments
                .Varint(46, audio.IsDrc ? 1 : (long?)null)
                .Varint(18, 640).Varint(19, 360)
                .Varint(29, sinceSeek)
                .Varint(34, 0)
                .Varint(36, elapsedMs)
                .Varint(39, random.Next(sinceSeek));
            var client = new ProtoWriter().Varint(16, spec.ClientName).String(17, spec.ClientVersion).String(18, "Windows").String(19, "10.0");
            var streamer = new ProtoWriter().Message(1, client).Bytes(2, spec.PoToken).Bytes(3, playbackCookie);
            foreach (var update in contextUpdates.Values) streamer.Message(5, update);
            var request = new ProtoWriter().Message(1, state);
            if (cursor != null) request.Message(2, audio.Id());
            if (buffered != null) request.Message(3, buffered);
            request.Bytes(5, spec.UstreamerConfig).Message(16, audio.Id());
            if (video != null) request.Message(17, video.Id());
            request.Message(19, streamer);
            return request.ToArray();
        }

        /// <summary>Reads UMP framing off a network stream without holding the whole answer in memory.</summary>
        private sealed class UmpReader
        {
            private readonly Stream stream;
            private readonly byte[] buffer = new byte[64 * 1024];
            private int start, end;

            public UmpReader(Stream stream) { this.stream = stream; }

            private async Task<bool> FillAsync(CancellationToken cancel)
            {
                if (start < end) return true;
                start = 0;
                end = await stream.ReadAsync(buffer, 0, buffer.Length, cancel).ConfigureAwait(false);
                return end > 0;
            }

            public async Task<int> ByteAsync(CancellationToken cancel)
            {
                if (!await FillAsync(cancel).ConfigureAwait(false)) throw new IOException("The download's answer was cut short.");
                return buffer[start++];
            }

            /// <summary>The UMP varint (not protobuf's): a prefix byte gives the size. -1 at a clean end of stream.</summary>
            public async Task<long> VarintAsync(CancellationToken cancel, bool endAllowed)
            {
                if (!await FillAsync(cancel).ConfigureAwait(false))
                {
                    if (endAllowed) return -1;
                    throw new IOException("The download's answer was cut short.");
                }
                int prefix = buffer[start++];
                if (prefix < 0x80) return prefix;
                if (prefix < 0xC0) return (prefix & 0x3F) + 64L * await ByteAsync(cancel).ConfigureAwait(false);
                if (prefix < 0xE0)
                {
                    long b1 = await ByteAsync(cancel).ConfigureAwait(false), b2 = await ByteAsync(cancel).ConfigureAwait(false);
                    return (prefix & 0x1F) + 32L * (b1 + 256L * b2);
                }
                if (prefix < 0xF0)
                {
                    long b1 = await ByteAsync(cancel).ConfigureAwait(false), b2 = await ByteAsync(cancel).ConfigureAwait(false), b3 = await ByteAsync(cancel).ConfigureAwait(false);
                    return (prefix & 0x0F) + 16L * (b1 + 256L * (b2 + 256L * b3));
                }
                long c1 = await ByteAsync(cancel).ConfigureAwait(false), c2 = await ByteAsync(cancel).ConfigureAwait(false),
                     c3 = await ByteAsync(cancel).ConfigureAwait(false), c4 = await ByteAsync(cancel).ConfigureAwait(false);
                return c1 + 256L * (c2 + 256L * (c3 + 256L * c4));
            }

            public async Task<byte[]> BytesAsync(long count, CancellationToken cancel)
            {
                if (count < 0 || count > 16 * 1024 * 1024) throw new IOException("The download's answer has a part of an impossible size.");
                var result = new byte[count];
                int done = 0;
                while (done < count)
                {
                    if (!await FillAsync(cancel).ConfigureAwait(false)) throw new IOException("The download's answer was cut short.");
                    int take = (int)Math.Min(count - done, end - start);
                    Buffer.BlockCopy(buffer, start, result, done, take);
                    start += take;
                    done += take;
                }
                return result;
            }

            public async Task SkipAsync(long count, CancellationToken cancel)
            {
                while (count > 0)
                {
                    if (!await FillAsync(cancel).ConfigureAwait(false)) throw new IOException("The download's answer was cut short.");
                    int take = (int)Math.Min(count, end - start);
                    start += take;
                    count -= take;
                }
            }

            public async Task CopyAsync(Stream sink, long count, CancellationToken cancel)
            {
                while (count > 0)
                {
                    if (!await FillAsync(cancel).ConfigureAwait(false)) throw new IOException("The download's answer was cut short.");
                    int take = (int)Math.Min(count, end - start);
                    await sink.WriteAsync(buffer, start, take, cancel).ConfigureAwait(false);
                    start += take;
                    count -= take;
                }
            }
        }
    }
}
