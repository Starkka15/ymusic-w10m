// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
using System;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Windows.Storage;

namespace YMusic.W10M.Services
{
    /// <summary>One small JSON document in the app's local folder, written off the UI thread, last write wins.</summary>
    public sealed class JsonFile
    {
        private readonly string path;
        private readonly object gate = new object();
        private string pending;
        private bool writing;

        public JsonFile(string name) { path = Path.Combine(ApplicationData.Current.LocalFolder.Path, name); }

        public JToken Read()
        {
            try { return File.Exists(path) ? JToken.Parse(File.ReadAllText(path)) : null; }
            catch (Exception error) { AppLog.Warn("store", Path.GetFileName(path) + " unreadable: " + error.Message); return null; }
        }

        public void Write(JToken document)
        {
            string text = document.ToString(Newtonsoft.Json.Formatting.None);
            lock (gate)
            {
                pending = text;
                if (writing) return;
                writing = true;
            }
            Task.Run(() =>
            {
                while (true)
                {
                    string next;
                    lock (gate)
                    {
                        next = pending;
                        pending = null;
                        if (next == null) { writing = false; return; }
                    }
                    try
                    {
                        File.WriteAllText(path + ".tmp", next);
                        if (File.Exists(path)) File.Delete(path);
                        File.Move(path + ".tmp", path);
                    }
                    catch (Exception error) { AppLog.Warn("store", Path.GetFileName(path) + " not saved: " + error.Message); }
                }
            });
        }
    }
}
