// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using Windows.Storage;

namespace YMusic.W10M.Services
{
    /// <summary>Recent log lines in memory, and the same lines in LocalFolder\ymusic.log for Device Portal.</summary>
    public static class AppLog
    {
        private const int Keep = 600;
        private static readonly object Gate = new object();
        private static readonly LinkedList<string> Lines = new LinkedList<string>();
        private static readonly StringBuilder Unwritten = new StringBuilder();
        private static readonly string FilePath = Path.Combine(ApplicationData.Current.LocalFolder.Path, "ymusic.log");
        private static Timer flusher;

        public static bool Verbose { get; set; }

        public static void Start()
        {
            try { File.WriteAllText(FilePath, ""); } catch (Exception) { }
            flusher = new Timer(state => Flush(), null, 2000, 2000);
        }

        public static void Write(string level, string tag, string message)
        {
            if (level == "D" && !Verbose) return;
            if (message != null && message.Length > 600) message = message.Substring(0, 600) + "...";
            string line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + level + " [" + tag + "] " + message;
            lock (Gate)
            {
                Lines.AddLast(line);
                if (Lines.Count > Keep) Lines.RemoveFirst();
                if (Unwritten.Length < 512 * 1024) Unwritten.Append(line).Append("\r\n");
            }
        }

        public static void Info(string tag, string message) { Write("I", tag, message); }
        public static void Warn(string tag, string message) { Write("W", tag, message); }

        public static string Snapshot()
        {
            lock (Gate) return string.Join("\n", Lines);
        }

        private static void Flush()
        {
            string text;
            lock (Gate)
            {
                if (Unwritten.Length == 0) return;
                text = Unwritten.ToString();
                Unwritten.Clear();
            }
            try { File.AppendAllText(FilePath, text); } catch (Exception) { }
        }
    }
}
