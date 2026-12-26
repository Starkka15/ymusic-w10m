// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Threading.Tasks;

namespace YMusic.Core.Engine
{
    /// <summary>The bundle's setTimeout / setInterval: one pipe per timer, a byte per tick.</summary>
    internal static class Timers
    {
        private static readonly byte[] Tick = { 1 };
        private const long MinIntervalMs = 4;

        public static void Install(JsRuntime runtime)
        {
            runtime.OnAccept("setTimeout", pipe => Run(pipe, false));
            runtime.OnAccept("setInterval", pipe => Run(pipe, true));
        }

        private static async Task Run(Pipe pipe, bool repeat)
        {
            long millis = 0;
            var frame = await pipe.ReadExactAsync(8).ConfigureAwait(false);
            if (frame != null)
            {
                for (int i = 0; i < 8; i++) millis = (millis << 8) | frame[i];
                if (millis < 0) millis = 0;
            }
            if (repeat && millis < MinIntervalMs) millis = MinIntervalMs;
            if (millis > int.MaxValue) millis = int.MaxValue;
            var cleared = pipe.WaitEndAsync();
            while (true)
            {
                var done = await Task.WhenAny(cleared, Task.Delay((int)millis)).ConfigureAwait(false);
                if (done == cleared) break;
                try { await pipe.SendAsync(Tick).ConfigureAwait(false); }
                catch (PipeException) { break; }
                if (!repeat) break;
            }
            await pipe.CloseWriteAsync(null).ConfigureAwait(false);
            await pipe.CloseReadAsync().ConfigureAwait(false);
        }
    }
}
