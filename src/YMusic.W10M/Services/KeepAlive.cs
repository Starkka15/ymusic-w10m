// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// With the screen off, the phone lets an app use the network only while it is playing sound: the moment a song
// ends, connections are refused, and some seconds later the app is suspended, so the next song never loads.
// While the user wants music, the stream player therefore plays silence whenever it has no song loaded
// (UwpMediaOutput.HoldSilence). A second player for the silence does not work: with one, the phone suspends the
// app as soon as it leaves the screen.
using System;
using System.ComponentModel;
using System.Threading.Tasks;

namespace YMusic.W10M.Services
{
    public sealed class KeepAlive
    {
        public static readonly KeepAlive Instance = new KeepAlive();

        // The player reports "not playing" for a moment at each song change, and the queue's next page is fetched
        // after its last song ends; the silence outlasts both.
        private const int LingerMs = 30000;

        private readonly object gate = new object();
        private bool attached;
        private int offSerial;

        private KeepAlive() { }

        /// <summary>Whether the user wants music from the stream player right now.</summary>
        public static bool Wanted
        {
            get { var service = PlayerService.Instance; return service.PlayWhenReady && service.Current != null && !service.LocalActive; }
        }

        /// <summary>Follows the player from now on.</summary>
        public void Attach()
        {
            lock (gate) { if (attached) return; attached = true; }
            PlayerService.Instance.PropertyChanged += (sender, e) => Follow();
            Follow();
        }

        private void Follow()
        {
            var output = EngineHost.Instance.Output;
            if (output == null) return;
            if (Wanted) { lock (gate) offSerial++; output.HoldSilence(true); return; }
            // A file is playing on the other player: two players at once is what gets the app suspended.
            if (PlayerService.Instance.LocalActive) { lock (gate) offSerial++; output.HoldSilence(false); return; }
            int mine;
            lock (gate) mine = ++offSerial;
            var later = Task.Delay(LingerMs).ContinueWith(task =>
            {
                lock (gate) if (mine != offSerial) return;
                if (!Wanted) output.HoldSilence(false);
            });
        }
    }
}
