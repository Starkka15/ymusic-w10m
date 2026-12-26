// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// The pipe multiplexer over YMusicV4's QuickJS transport; follows desktopRust/crates/ym-quickjs.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YMusic.Core.Engine
{
    public enum JsLogLevel { Debug = 0, Info = 1, Warn = 2, Error = 3, Rejection = 4 }

    public delegate Task PipeHandler(Pipe pipe);

    /// <summary>
    /// One QuickJS engine on its own native thread. Every native call and all pipe state live on
    /// that thread; the public methods post jobs to it and complete on the thread pool.
    /// </summary>
    public sealed class JsRuntime
    {
        public const int PipeCap = 64 * 1024;
        private const int PipeLow = PipeCap / 2;
        private const uint StackBytes = 16 * 1024 * 1024;

        private static readonly YmwThreadFn ThreadMain = EngineThread;
        private static readonly QjsInboundCb Inbound = OnInbound;

        private readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        private readonly Dictionary<uint, PipeState> pipes = new Dictionary<uint, PipeState>();
        private readonly object acceptLock = new object();
        private readonly Dictionary<string, PipeHandler> exact = new Dictionary<string, PipeHandler>();
        private readonly Dictionary<string, PipeHandler> prefix = new Dictionary<string, PipeHandler>();
        private readonly List<TaskCompletionSource<bool>> idleWaiters = new List<TaskCompletionSource<bool>>();
        private readonly TaskCompletionSource<bool> ready = NewTcs<bool>();
        private readonly TaskCompletionSource<bool> stopped = NewTcs<bool>();
        private readonly int appVersion;
        private readonly Action<JsLogLevel, string> onLog;
        private GCHandle self;
        private IntPtr native;
        private uint nextId = 1;
        private volatile bool closed;
        private object mseOwner;

        internal static TaskCompletionSource<T> NewTcs<T>()
        {
            return new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        private JsRuntime(int appVersion, Action<JsLogLevel, string> onLog)
        {
            this.appVersion = appVersion;
            this.onLog = onLog;
        }

        public static async Task<JsRuntime> CreateAsync(int appVersion, Action<JsLogLevel, string> onLog)
        {
            var runtime = new JsRuntime(appVersion, onLog);
            runtime.self = GCHandle.Alloc(runtime);
            if (Native.ymw_run_thread(ThreadMain, GCHandle.ToIntPtr(runtime.self), StackBytes) != 0)
            {
                runtime.self.Free();
                throw new PipeException("engine thread did not start");
            }
            await runtime.ready.Task.ConfigureAwait(false);
            Timers.Install(runtime);
            return runtime;
        }

        public bool IsClosed { get { return closed; } }

        // ---- accept registrations ----

        public void OnAccept(string command, PipeHandler handler)
        {
            lock (acceptLock) exact[command] = handler;
        }

        public void OnAcceptPrefix(string commandPrefix, PipeHandler handler)
        {
            lock (acceptLock) prefix[commandPrefix] = handler;
        }

        public void RemoveAccept(string command, PipeHandler handler)
        {
            lock (acceptLock)
            {
                PipeHandler current;
                if (exact.TryGetValue(command, out current) && ReferenceEquals(current, handler)) exact.Remove(command);
            }
        }

        private PipeHandler Lookup(string command)
        {
            lock (acceptLock)
            {
                PipeHandler handler;
                if (exact.TryGetValue(command, out handler)) return handler;
                string best = null;
                foreach (var entry in prefix)
                {
                    if (command.StartsWith(entry.Key, StringComparison.Ordinal) && (best == null || entry.Key.Length > best.Length))
                    {
                        best = entry.Key;
                        handler = entry.Value;
                    }
                }
                return handler;
            }
        }

        // ---- jobs ----

        internal bool Post(Action job)
        {
            if (closed) return false;
            try { jobs.Add(job); return true; }
            catch (InvalidOperationException) { return false; }
        }

        internal Task<T> Call<T>(Func<T> job)
        {
            var tcs = NewTcs<T>();
            bool posted = Post(() =>
            {
                try { tcs.TrySetResult(job()); }
                catch (Exception error) { tcs.TrySetException(error); }
            });
            if (!posted) tcs.TrySetException(new RuntimeClosedException());
            return tcs.Task;
        }

        internal Task Call(Action job)
        {
            return Call<bool>(() => { job(); return true; });
        }

        // ---- public engine API ----

        public Task EvalEngineAsync(string script)
        {
            return Call(() =>
            {
                var text = Native.Utf8(script);
                try
                {
                    IntPtr err;
                    if (Native.qjs_eval_engine(native, text, out err) != 0)
                        throw new PipeException(Native.TakeCString(err) ?? "engine script failed");
                }
                finally { Native.FreeUtf8(text); }
            });
        }

        public Task<string> EvalAsync(string script, string filename)
        {
            return Call(() =>
            {
                var text = Native.Utf8(script);
                var name = Native.Utf8(filename);
                try
                {
                    int isError;
                    var result = Native.TakeCString(Native.qjs_eval_sync(native, text, name, out isError));
                    if (isError != 0) throw new PipeException(result ?? "error");
                    return result;
                }
                finally { Native.FreeUtf8(text); Native.FreeUtf8(name); }
            });
        }

        public async Task<Pipe> OpenPipeAsync(string command)
        {
            uint id = await Call(() => OpenNow(command)).ConfigureAwait(false);
            return new Pipe(this, id, command, false);
        }

        /// <summary>Open, half-close and read a command the bundle answers within the open call.</summary>
        public Task<string> OpenReadNowAsync(string command)
        {
            return Call(() =>
            {
                uint id = OpenNow(command);
                try
                {
                    CloseWriteNow(id, null);
                    PipeState pipe;
                    if (!pipes.TryGetValue(id, out pipe)) throw new RuntimeClosedException();
                    if (pipe.ResetReason != null) throw new PipeResetException(pipe.ResetReason);
                    if (!pipe.WriteEnded) throw new PipeException("\"" + command + "\" did not complete synchronously");
                    var body = pipe.Inbound.TakeAll();
                    return Encoding.UTF8.GetString(body, 0, body.Length);
                }
                finally { Release(id); }
            });
        }

        public void FireEvent(string name)
        {
            Task.Run(async () =>
            {
                try
                {
                    var pipe = await OpenPipeAsync("event").ConfigureAwait(false);
                    try
                    {
                        await pipe.SendAsync(Encoding.UTF8.GetBytes(name)).ConfigureAwait(false);
                        await pipe.CloseWriteAsync(null).ConfigureAwait(false);
                    }
                    finally { await pipe.CloseReadAsync().ConfigureAwait(false); pipe.Dispose(); }
                }
                catch (PipeException) { }
            });
        }

        public async Task AwaitIdleAsync()
        {
            Task waiter = await Call(() =>
            {
                if (IsIdle()) return (Task)Task.FromResult(true);
                var tcs = NewTcs<bool>();
                idleWaiters.Add(tcs);
                return tcs.Task;
            }).ConfigureAwait(false);
            await waiter.ConfigureAwait(false);
        }

        /// <summary>Binds the MSE vtable; <paramref name="owner"/> is kept alive with the engine.</summary>
        public Task AttachMseHostAsync(IntPtr host, IntPtr vtable, object owner)
        {
            return Call(() =>
            {
                Native.qjs_set_mse_host(native, host, vtable);
                mseOwner = owner;
            });
        }

        /// <summary>Runs <paramref name="job"/> on the engine thread (the thread the MSE natives call on).</summary>
        public Task RunOnEngineThreadAsync(Action job)
        {
            return Call(job);
        }

        public async Task CloseAsync()
        {
            if (closed) return;
            closed = true;
            try { jobs.CompleteAdding(); } catch (ObjectDisposedException) { }
            await stopped.Task.ConfigureAwait(false);
        }

        // ---- engine thread ----

        private static void EngineThread(IntPtr arg)
        {
            var handle = GCHandle.FromIntPtr(arg);
            var runtime = (JsRuntime)handle.Target;
            runtime.RunLoop(arg);
            handle.Free();
        }

        private void RunLoop(IntPtr user)
        {
            try
            {
                native = Native.qjs_create(appVersion, IntPtr.Zero, Inbound, user);
            }
            catch (Exception error)
            {
                ready.TrySetException(error);
                stopped.TrySetResult(true);
                return;
            }
            if (native == IntPtr.Zero)
            {
                ready.TrySetException(new PipeException("qjs_create failed"));
                stopped.TrySetResult(true);
                return;
            }
            ready.TrySetResult(true);
            foreach (var job in jobs.GetConsumingEnumerable())
            {
                try { job(); }
                catch (Exception error) { Log(JsLogLevel.Error, "engine job failed: " + error); }
            }
            Teardown();
            stopped.TrySetResult(true);
        }

        private void Log(JsLogLevel level, string message)
        {
            var log = onLog;
            if (log != null)
            {
                try { log(level, message); } catch (Exception) { }
            }
        }

        private static int OnInbound(IntPtr user, int op, uint id, IntPtr data, UIntPtr len)
        {
            try
            {
                var runtime = (JsRuntime)GCHandle.FromIntPtr(user).Target;
                int count = (int)len.ToUInt32();
                switch (op)
                {
                    case Native.OpOpen: return runtime.OnOpen(id, ReadUtf8(data, count));
                    case Native.OpWrite: return runtime.OnWrite(id, data, count);
                    case Native.OpCloseWrite:
                        runtime.OnCloseWrite(id, data == IntPtr.Zero ? null : ReadUtf8(data, count));
                        return 0;
                    case Native.OpCloseRead: runtime.OnCloseRead(id); return 0;
                    case Native.OpDrain: runtime.OnDrain(id); return 0;
                    case Native.OpLog:
                        runtime.Log(id <= 4 ? (JsLogLevel)id : JsLogLevel.Error, ReadUtf8(data, count));
                        return 0;
                    default: return -1;
                }
            }
            catch (Exception)
            {
                return -1;
            }
        }

        private static string ReadUtf8(IntPtr data, int count)
        {
            if (data == IntPtr.Zero || count == 0) return "";
            var bytes = new byte[count];
            Marshal.Copy(data, bytes, 0, count);
            return Encoding.UTF8.GetString(bytes, 0, count);
        }

        private int OnOpen(uint id, string command)
        {
            var handler = Lookup(command);
            if (handler == null || pipes.ContainsKey(id)) return -1;
            pipes[id] = new PipeState();
            var pipe = new Pipe(this, id, command, true);
            Task.Run(async () =>
            {
                Exception failure = null;
                try { await handler(pipe).ConfigureAwait(false); }
                catch (Exception error) { failure = error; }
                Post(() =>
                {
                    if (failure != null)
                    {
                        CloseReadNow(id);
                        CloseWriteNow(id, failure.Message);
                    }
                    Release(id);
                });
            });
            return 0;
        }

        private int OnWrite(uint id, IntPtr data, int count)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe) || pipe.ReadClosed || pipe.WriteEnded) return -1;
            int pos = 0;
            var reader = pipe.Reader;
            if (reader != null)
            {
                pipe.Reader = null;
                int take = Math.Min(count, pipe.ReaderMax);
                var chunk = new byte[take];
                Marshal.Copy(data, chunk, 0, take);
                if (reader.TrySetResult(chunk)) pos = take;
            }
            int room = Math.Max(0, PipeCap - pipe.Inbound.Length);
            int buffered = Math.Min(count - pos, room);
            if (buffered > 0)
            {
                var chunk = new byte[buffered];
                Marshal.Copy(IntPtr.Add(data, pos), chunk, 0, buffered);
                pipe.Inbound.Append(chunk);
                pos += buffered;
            }
            if (pos < count) pipe.PeerBlocked = true;
            return pos;
        }

        private void OnCloseWrite(uint id, string reason)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) return;
            pipe.WriteEnded = true;
            var reader = pipe.Reader;
            pipe.Reader = null;
            if (reason != null)
            {
                pipe.Inbound.Clear();
                pipe.ResetReason = reason;
                if (reader != null) reader.TrySetException(new PipeResetException(reason));
            }
            else if (reader != null)
            {
                reader.TrySetResult(null);
            }
            NotifyIfIdle();
        }

        private void OnCloseRead(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) return;
            pipe.PeerReadClosed = true;
            var writer = pipe.Writer;
            pipe.Writer = null;
            if (writer != null) writer.TrySetException(new PipeBrokenException("broken pipe: the peer closed its read end"));
        }

        private void OnDrain(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) return;
            var writer = pipe.Writer;
            pipe.Writer = null;
            if (writer == null || !writer.TrySetResult(true)) pipe.DrainCredit = true;
        }

        private uint OpenNow(string command)
        {
            uint id = nextId;
            nextId += 2;
            pipes[id] = new PipeState();
            var text = Native.Utf8(command);
            int rc;
            try { rc = Native.qjs_open(native, id, text); }
            finally { Native.FreeUtf8(text); }
            if (rc < 0)
            {
                pipes.Remove(id);
                NotifyIfIdle();
                throw new PipeRefusedException(command);
            }
            return id;
        }

        /// <summary>Null result = END. A parked read completes from OnWrite / OnCloseWrite.</summary>
        internal Task<byte[]> BeginReceive(uint id, int max)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) throw new RuntimeClosedException();
            if (pipe.ReadClosed) throw new PipeException("receive() after the read side was closed");
            if (pipe.ResetReason != null) throw new PipeResetException(pipe.ResetReason);
            if (max == 0) return Task.FromResult(new byte[0]);
            if (pipe.Inbound.Length == 0)
            {
                if (pipe.WriteEnded) return Task.FromResult<byte[]>(null);
                if (pipe.Reader != null && !pipe.Reader.Task.IsCompleted)
                    throw new PipeException("concurrent receive() on the same pipe");
                pipe.Reader = NewTcs<byte[]>();
                pipe.ReaderMax = max;
                return pipe.Reader.Task;
            }
            var chunk = pipe.Inbound.Take(max);
            if (pipe.PeerBlocked && pipe.Inbound.Length <= PipeLow)
            {
                pipe.PeerBlocked = false;
                Native.qjs_drain(native, id);
            }
            return Task.FromResult(chunk);
        }

        internal void BeginSend(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) throw new RuntimeClosedException();
            if (pipe.Sending) throw new PipeException("concurrent send() on the same pipe");
            if (pipe.WeEnded) throw new PipeBrokenException("send() after close");
            pipe.Sending = true;
            pipe.DrainCredit = false;
        }

        /// <summary>Writes what the C buffer takes. Returns the count, and a task when the rest must wait for DRAIN.</summary>
        internal int WriteStep(uint id, byte[] data, int offset, int count, out Task parked)
        {
            parked = null;
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) throw new RuntimeClosedException();
            if (pipe.PeerReadClosed) throw new PipeBrokenException("broken pipe: the peer closed its read end");
            int written;
            var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
            try
            {
                written = Native.qjs_write(native, id, IntPtr.Add(pin.AddrOfPinnedObject(), offset), new UIntPtr((uint)count));
            }
            finally { pin.Free(); }
            if (!pipes.TryGetValue(id, out pipe)) throw new RuntimeClosedException();
            if (written < 0)
            {
                pipe.PeerReadClosed = true;
                throw new PipeBrokenException("broken pipe: the peer closed its read end");
            }
            if (written == count) return written;
            if (pipe.DrainCredit)
            {
                pipe.DrainCredit = false;
                return written;
            }
            if (pipe.PeerReadClosed) throw new PipeBrokenException("broken pipe: the peer closed its read end");
            pipe.Writer = NewTcs<bool>();
            parked = pipe.Writer.Task;
            return written;
        }

        internal void EndSend(uint id)
        {
            PipeState pipe;
            if (pipes.TryGetValue(id, out pipe)) pipe.Sending = false;
        }

        internal void AbortSend(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) return;
            pipe.Sending = false;
            pipe.Writer = null;
            if (pipe.WeEnded || pipe.PeerReadClosed) return;
            pipe.WeEnded = true;
            NativeCloseWrite(id, "send aborted mid-stream");
            NotifyIfIdle();
        }

        internal void CloseWriteNow(uint id, string reason)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe) || pipe.WeEnded) return;
            pipe.WeEnded = true;
            var writer = pipe.Writer;
            pipe.Writer = null;
            if (reason == null && writer != null) reason = "closed while a send was in progress";
            NativeCloseWrite(id, reason);
            if (writer != null) writer.TrySetException(new PipeBrokenException("send aborted by close"));
            NotifyIfIdle();
        }

        private void NativeCloseWrite(uint id, string reason)
        {
            var text = reason == null ? IntPtr.Zero : Native.Utf8(reason.Replace('\0', ' '));
            try { Native.qjs_close_write(native, id, text); }
            finally { Native.FreeUtf8(text); }
        }

        internal void CloseReadNow(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe) || pipe.ReadClosed) return;
            pipe.ReadClosed = true;
            pipe.Inbound.Clear();
            var reader = pipe.Reader;
            pipe.Reader = null;
            if (reader != null) reader.TrySetException(new PipeException("receive() after the read side was closed"));
            Native.qjs_close_read(native, id);
            NotifyIfIdle();
        }

        internal void Release(uint id)
        {
            PipeState pipe;
            if (!pipes.TryGetValue(id, out pipe)) return;
            if (!pipe.ReadClosed) CloseReadNow(id);
            if (!pipe.WeEnded) CloseWriteNow(id, "pipe dropped without close");
            pipes.Remove(id);
            NotifyIfIdle();
        }

        private bool IsIdle()
        {
            foreach (var pipe in pipes.Values)
            {
                if (!(pipe.WeEnded && (pipe.WriteEnded || pipe.ReadClosed))) return false;
            }
            return true;
        }

        private void NotifyIfIdle()
        {
            if (idleWaiters.Count == 0 || !IsIdle()) return;
            var waiters = idleWaiters.ToArray();
            idleWaiters.Clear();
            foreach (var waiter in waiters) waiter.TrySetResult(true);
        }

        private void Teardown()
        {
            closed = true;
            foreach (var pipe in pipes.Values)
            {
                if (pipe.Reader != null) pipe.Reader.TrySetException(new RuntimeClosedException());
                if (pipe.Writer != null) pipe.Writer.TrySetException(new RuntimeClosedException());
            }
            pipes.Clear();
            foreach (var waiter in idleWaiters) waiter.TrySetResult(true);
            idleWaiters.Clear();
            if (native != IntPtr.Zero)
            {
                Native.qjs_close(native);
                native = IntPtr.Zero;
            }
            mseOwner = null;
        }
    }

    internal sealed class PipeState
    {
        public readonly ByteQueue Inbound = new ByteQueue();
        public bool WriteEnded;
        public string ResetReason;
        public bool ReadClosed;
        public bool PeerBlocked;
        public TaskCompletionSource<byte[]> Reader;
        public int ReaderMax;
        public bool Sending;
        public bool DrainCredit;
        public bool PeerReadClosed;
        public bool WeEnded;
        public TaskCompletionSource<bool> Writer;
    }

    internal sealed class ByteQueue
    {
        private readonly Queue<byte[]> chunks = new Queue<byte[]>();
        private int headOffset;

        public int Length { get; private set; }

        public void Append(byte[] chunk)
        {
            if (chunk.Length == 0) return;
            chunks.Enqueue(chunk);
            Length += chunk.Length;
        }

        public byte[] Take(int max)
        {
            int count = Math.Min(max, Length);
            var result = new byte[count];
            int done = 0;
            while (done < count)
            {
                var head = chunks.Peek();
                int n = Math.Min(head.Length - headOffset, count - done);
                Buffer.BlockCopy(head, headOffset, result, done, n);
                done += n;
                headOffset += n;
                if (headOffset == head.Length)
                {
                    chunks.Dequeue();
                    headOffset = 0;
                }
            }
            Length -= count;
            return result;
        }

        public byte[] TakeAll() { return Take(Length); }

        public void Clear()
        {
            chunks.Clear();
            headOffset = 0;
            Length = 0;
        }
    }
}
