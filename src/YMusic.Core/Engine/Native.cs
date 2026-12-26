// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Runtime.InteropServices;

namespace YMusic.Core.Engine
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    internal delegate int QjsInboundCb(IntPtr user, int op, uint id, IntPtr data, UIntPtr len);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    internal delegate void YmwThreadFn(IntPtr arg);

    internal static class Native
    {
        private const string Dll = "ymqjs.dll";

        public const int OpOpen = 0;
        public const int OpWrite = 1;
        public const int OpCloseWrite = 2;
        public const int OpCloseRead = 3;
        public const int OpDrain = 4;
        public const int OpLog = 5;

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr qjs_create(int appVersion, IntPtr versionsJson, QjsInboundCb cb, IntPtr user);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int qjs_eval_engine(IntPtr e, IntPtr script, out IntPtr err);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr qjs_eval_sync(IntPtr e, IntPtr script, IntPtr filename, out int isError);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int qjs_open(IntPtr e, uint id, IntPtr command);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int qjs_write(IntPtr e, uint id, IntPtr data, UIntPtr len);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_close_write(IntPtr e, uint id, IntPtr reason);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_close_read(IntPtr e, uint id);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_drain(IntPtr e, uint id);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_close(IntPtr e);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_free(IntPtr p);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern void qjs_set_mse_host(IntPtr e, IntPtr host, IntPtr vt);

        [DllImport(Dll, CallingConvention = CallingConvention.Cdecl)]
        public static extern int ymw_run_thread(YmwThreadFn fn, IntPtr arg, uint stackBytes);

        /// <summary>NUL-terminated UTF-8 copy on the native heap; free with <see cref="FreeUtf8"/>.</summary>
        public static IntPtr Utf8(string text)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            var p = Marshal.AllocHGlobal(bytes.Length + 1);
            Marshal.Copy(bytes, 0, p, bytes.Length);
            Marshal.WriteByte(p, bytes.Length, 0);
            return p;
        }

        public static void FreeUtf8(IntPtr p)
        {
            if (p != IntPtr.Zero) Marshal.FreeHGlobal(p);
        }

        public static string TakeCString(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0) len++;
            var bytes = new byte[len];
            Marshal.Copy(p, bytes, 0, len);
            qjs_free(p);
            return System.Text.Encoding.UTF8.GetString(bytes, 0, len);
        }
    }
}
