// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace YMusic.Core.Engine
{
    public sealed class HeadException : Exception
    {
        public bool Missing { get; }
        public HeadException(string message, bool missing = false) : base(message) { Missing = missing; }
    }

    /// <summary>Reads self-framing JSON values off a pipe, keeping what follows them.</summary>
    public sealed class JsonPipeReader
    {
        private const int MaxValueBytes = 1024 * 1024;
        private readonly Pipe pipe;
        private byte[] buffer = new byte[0];

        public JsonPipeReader(Pipe pipe) { this.pipe = pipe; }

        /// <summary>Bytes received after the last value read.</summary>
        public byte[] Trailing { get { return buffer; } }

        /// <summary>The next value, or null when the peer ended with nothing but whitespace left.</summary>
        public async Task<JToken> ReadValueAsync()
        {
            while (true)
            {
                int end = JsonScan.EndOfValue(buffer, buffer.Length);
                if (end == JsonScan.Malformed) throw new HeadException("malformed head: unexpected character");
                if (end > 0)
                {
                    var text = Encoding.UTF8.GetString(buffer, 0, end);
                    var rest = new byte[buffer.Length - end];
                    Buffer.BlockCopy(buffer, end, rest, 0, rest.Length);
                    buffer = rest;
                    try
                    {
                        using (var reader = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None })
                            return JToken.ReadFrom(reader);
                    }
                    catch (JsonException error) { throw new HeadException("malformed head: " + error.Message); }
                }
                if (buffer.Length > MaxValueBytes) throw new HeadException("malformed head: head too large");
                var chunk = await pipe.ReceiveAsync(JsRuntime.PipeCap).ConfigureAwait(false);
                if (chunk == null)
                {
                    if (JsonScan.IsBlank(buffer)) return null;
                    throw new HeadException("malformed head: truncated");
                }
                var grown = new byte[buffer.Length + chunk.Length];
                Buffer.BlockCopy(buffer, 0, grown, 0, buffer.Length);
                Buffer.BlockCopy(chunk, 0, grown, buffer.Length, chunk.Length);
                buffer = grown;
            }
        }

        public async Task<JObject> ReadHeadAsync()
        {
            var value = await ReadValueAsync().ConfigureAwait(false);
            if (value == null) throw new HeadException("head missing: the peer ended first", true);
            var head = value as JObject;
            if (head == null) throw new HeadException("malformed head: head is not a JSON object");
            return head;
        }
    }

    internal static class JsonScan
    {
        public const int Incomplete = 0;
        public const int Malformed = -1;

        public static bool IsBlank(byte[] data)
        {
            foreach (byte b in data)
            {
                if (b != ' ' && b != '\n' && b != '\r' && b != '\t') return false;
            }
            return true;
        }

        /// <summary>Index just past the first complete JSON value, 0 when more bytes are needed, -1 on garbage.</summary>
        public static int EndOfValue(byte[] data, int length)
        {
            int i = 0;
            while (i < length && (data[i] == ' ' || data[i] == '\n' || data[i] == '\r' || data[i] == '\t')) i++;
            if (i == length) return Incomplete;
            byte first = data[i];
            if (first == '{' || first == '[')
            {
                int depth = 0;
                bool inString = false, escaped = false;
                for (; i < length; i++)
                {
                    byte b = data[i];
                    if (inString)
                    {
                        if (escaped) escaped = false;
                        else if (b == '\\') escaped = true;
                        else if (b == '"') inString = false;
                        continue;
                    }
                    if (b == '"') inString = true;
                    else if (b == '{' || b == '[') depth++;
                    else if (b == '}' || b == ']')
                    {
                        depth--;
                        if (depth == 0) return i + 1;
                    }
                }
                return Incomplete;
            }
            if (first == '"')
            {
                bool escaped = false;
                for (i++; i < length; i++)
                {
                    byte b = data[i];
                    if (escaped) escaped = false;
                    else if (b == '\\') escaped = true;
                    else if (b == '"') return i + 1;
                }
                return Incomplete;
            }
            if (first == '-' || (first >= '0' && first <= '9') || first == 't' || first == 'f' || first == 'n')
            {
                // A bare scalar ends at the first delimiter; at the end of the buffer it may still grow.
                for (; i < length; i++)
                {
                    byte b = data[i];
                    if (b == ' ' || b == '\n' || b == '\r' || b == '\t' || b == ',' || b == '}' || b == ']') return i;
                }
                return Incomplete;
            }
            return Malformed;
        }
    }
}
