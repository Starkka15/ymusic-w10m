// YMusic for Windows 10 Mobile (unofficial port of YMusicV4, GPL-3.0).
// Evaluated in the player runtime after its bundle loads. The bundle asks the host about video
// codecs only, and calls every audio container playable; this narrows audio to what the device
// decodes. Opus in WebM is YouTube's better ladder (itag 251) and needs the system Opus decoder;
// without it, refusing WebM audio makes YouTube's player pick AAC in MP4 (itag 140).
using System.Threading.Tasks;

namespace YMusic.Core.Engine
{
    public static class PlayerShims
    {
        private const string Script = @"(function () {
  var ms = globalThis.MediaSource;
  if (!ms || typeof ms.isTypeSupported !== 'function') return 'no MediaSource';
  var never = /vorbis|ec-3|ac-3/i;
  var webmAudio = /audio\/webm|opus/i;
  var refused = function (mime) {
    var m = String(mime);
    return never.test(m) || (globalThis.__ymwNoOpus === true && webmAudio.test(m));
  };
  var inner = ms.isTypeSupported;
  var outer = function (mime) {
    if (refused(mime)) return false;
    return inner.call(this, mime);
  };
  ms.isTypeSupported = typeof __nativeFn === 'function' ? __nativeFn('isTypeSupported', outer, 1) : outer;
  var media = globalThis.HTMLMediaElement && globalThis.HTMLMediaElement.prototype;
  if (media && typeof media.canPlayType === 'function') {
    var innerCan = media.canPlayType;
    var outerCan = function (type) {
      if (refused(type)) return '';
      return innerCan.call(this, type);
    };
    media.canPlayType = typeof __nativeFn === 'function' ? __nativeFn('canPlayType', outerCan, 1) : outerCan;
  }
  return 'ok';
})()";

        /// <summary>Call once, before player/init. <paramref name="opus"/>: offer Opus/WebM audio.</summary>
        public static async Task<string> InstallAsync(JsRuntime runtime, bool opus)
        {
            await SetOpusAsync(runtime, opus).ConfigureAwait(false);
            return await runtime.EvalAsync(Script, "w10m-shims.js").ConfigureAwait(false);
        }

        /// <summary>Takes effect at the next load: YouTube's player asks again per video.</summary>
        public static Task<string> SetOpusAsync(JsRuntime runtime, bool opus)
        {
            return runtime.EvalAsync("globalThis.__ymwNoOpus = " + (opus ? "false" : "true") + "; 'ok'", "w10m-opus.js");
        }
    }
}
