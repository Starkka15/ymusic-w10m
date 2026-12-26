// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using YMusic.Core.Engine;

namespace YMusic.Core.Host
{
    /// <summary>A caller bug in a one-shot request: answered with the protocol's request code.</summary>
    internal sealed class RequestException : Exception
    {
        public RequestException(string message) : base(message) { }
    }

    internal sealed class CodedException : Exception
    {
        public WireError Wire { get; }
        public CodedException(WireError wire) : base(wire.Message) { Wire = wire; }
    }

    internal sealed class OneShot
    {
        public Pipe Pipe;
        public JObject Head;
        public byte[] Trailing;

        public string RequiredString(string field)
        {
            var value = Head[field] as JValue;
            var text = value != null && value.Type == JTokenType.String ? (string)value : null;
            if (string.IsNullOrEmpty(text)) throw new RequestException("request missing '" + field + "'");
            return text;
        }

        public Task SendJsonAsync(JToken value)
        {
            return Pipe.SendAsync(value.ToString(Formatting.None));
        }
    }

    internal static class Serve
    {
        /// <summary>
        /// The one-shot envelope: read the JSON head, run the handler, END on success or RESET
        /// with a structured reason. A caller that hung up is the one silent path.
        /// </summary>
        public static async Task Run(Pipe pipe, HostLog log, string tag, string requestCode, string failureCode,
            Func<OneShot, Task> handle)
        {
            var reader = new JsonPipeReader(pipe);
            JObject head;
            try
            {
                head = await reader.ReadHeadAsync().ConfigureAwait(false);
            }
            catch (PipeResetException)
            {
                await pipe.CloseReadAsync().ConfigureAwait(false);
                return;
            }
            catch (HeadException error)
            {
                var message = "malformed " + tag + " head: " + error.Message;
                log.Warn(tag, requestCode + " " + message);
                await pipe.CloseWriteAsync(new WireError(requestCode, message).ToReason()).ConfigureAwait(false);
                await pipe.CloseReadAsync().ConfigureAwait(false);
                return;
            }
            var request = new OneShot { Pipe = pipe, Head = head, Trailing = reader.Trailing };
            try
            {
                await handle(request).ConfigureAwait(false);
                await pipe.CloseWriteAsync(null).ConfigureAwait(false);
            }
            catch (PipeException)
            {
                // The caller hung up.
            }
            catch (Exception error)
            {
                WireError wire;
                var coded = error as CodedException;
                if (coded != null) wire = coded.Wire;
                else if (error is RequestException) wire = new WireError(requestCode, error.Message);
                else wire = new WireError(EngineException.FindSiteCode(error.Message) ?? failureCode, error.Message);
                log.Warn(tag, wire.Code + " " + wire.Message);
                await pipe.CloseWriteAsync(wire.ToReason()).ConfigureAwait(false);
            }
            await pipe.CloseReadAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Where host-side protocol lines go; the app wires its own sink.</summary>
    public sealed class HostLog
    {
        private readonly Action<string, string, string> sink;

        public HostLog(Action<string, string, string> sink) { this.sink = sink; }

        public void Debug(string tag, string message) { Write("D", tag, message); }
        public void Info(string tag, string message) { Write("I", tag, message); }
        public void Warn(string tag, string message) { Write("W", tag, message); }
        public void Error(string tag, string message) { Write("E", tag, message); }

        private void Write(string level, string tag, string message)
        {
            var target = sink;
            if (target == null) return;
            try { target(level, tag, message); } catch (Exception) { }
        }
    }
}
