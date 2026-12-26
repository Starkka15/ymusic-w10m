// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace YMusic.Core.Engine
{
    /// <summary>The pair of ends this side holds of one duplex, flow-controlled pipe to the JS engine.</summary>
    public sealed class Pipe : IDisposable
    {
        private readonly JsRuntime runtime;
        private readonly uint id;
        private readonly bool served;
        private bool disposed;

        internal Pipe(JsRuntime runtime, uint id, string command, bool served)
        {
            this.runtime = runtime;
            this.id = id;
            this.served = served;
            Command = command;
        }

        public string Command { get; }

        /// <summary>Up to <paramref name="max"/> bytes; null at END. Throws <see cref="PipeResetException"/> on RESET.</summary>
        public async Task<byte[]> ReceiveAsync(int max)
        {
            Task<byte[]> parked = await runtime.Call(() => runtime.BeginReceive(id, max)).ConfigureAwait(false);
            return await parked.ConfigureAwait(false);
        }

        public async Task<byte[]> ReadToEndAsync()
        {
            var buffer = new MemoryStream();
            while (true)
            {
                var chunk = await ReceiveAsync(JsRuntime.PipeCap).ConfigureAwait(false);
                if (chunk == null) break;
                buffer.Write(chunk, 0, chunk.Length);
            }
            return buffer.ToArray();
        }

        /// <summary>Exactly <paramref name="count"/> bytes, or null when the peer ended first.</summary>
        public async Task<byte[]> ReadExactAsync(int count)
        {
            var result = new byte[count];
            int done = 0;
            while (done < count)
            {
                var chunk = await ReceiveAsync(count - done).ConfigureAwait(false);
                if (chunk == null) return null;
                Buffer.BlockCopy(chunk, 0, result, done, chunk.Length);
                done += chunk.Length;
            }
            return result;
        }

        /// <summary>Completes when the peer ends or resets its write side.</summary>
        public async Task WaitEndAsync()
        {
            try
            {
                while (await ReceiveAsync(JsRuntime.PipeCap).ConfigureAwait(false) != null) { }
            }
            catch (PipeException) { }
        }

        public Task SendAsync(byte[] data) { return SendAsync(data, 0, data.Length); }

        public Task SendAsync(string text) { return SendAsync(Encoding.UTF8.GetBytes(text)); }

        public async Task SendAsync(byte[] data, int offset, int count)
        {
            if (count == 0) return;
            await runtime.Call(() => runtime.BeginSend(id)).ConfigureAwait(false);
            bool finished = false;
            try
            {
                while (count > 0)
                {
                    int off = offset, len = count;
                    Task parked = null;
                    int written = await runtime.Call(() => runtime.WriteStep(id, data, off, len, out parked)).ConfigureAwait(false);
                    offset += written;
                    count -= written;
                    if (parked != null) await parked.ConfigureAwait(false);
                }
                finished = true;
            }
            finally
            {
                if (finished) await runtime.Call(() => runtime.EndSend(id)).ConfigureAwait(false);
                else runtime.Post(() => runtime.AbortSend(id));
            }
        }

        /// <summary>END (reason null) or RESET.</summary>
        public async Task CloseWriteAsync(string reason)
        {
            try { await runtime.Call(() => runtime.CloseWriteNow(id, reason)).ConfigureAwait(false); }
            catch (RuntimeClosedException) { }
        }

        public async Task CloseReadAsync()
        {
            try { await runtime.Call(() => runtime.CloseReadNow(id)).ConfigureAwait(false); }
            catch (RuntimeClosedException) { }
        }

        public async Task AbortAsync(string reason)
        {
            await CloseReadAsync().ConfigureAwait(false);
            await CloseWriteAsync(reason).ConfigureAwait(false);
        }

        /// <summary>Releases a pipe this side opened. Served pipes are released when their handler returns.</summary>
        public void Dispose()
        {
            if (disposed || served) return;
            disposed = true;
            runtime.Post(() => runtime.Release(id));
        }
    }
}
