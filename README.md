# YMusic for Windows 10 Mobile (unofficial)

A port of [YMusic](https://github.com/ymusic-io/YMusicV4) to Windows 10 Mobile (ARM, build 15063 and
later). It is not made or endorsed by the YMusic authors, and is not affiliated with YouTube or Google.

The app runs YMusic's own engine unchanged: its two JavaScript bundles (`engine.js` for feeds and
search, `player.js` for YouTube's headless web player) inside YMusic's patched QuickJS. What is new
here is the host around them, written for UWP, and the interface.

## What works

- YouTube Music (home, explore, new releases, charts, library) and Discover (YouTube home, trending,
  recommended, most played, account), with playlist, album, artist and channel pages.
- Search over Music or YouTube, with suggestions, history and YouTube's filters.
- Playback with a queue: shuffle, repeat, play next, add to queue, a radio that keeps extending,
  sleep timer, speed, lock-screen controls and background audio.
- Downloads: songs saved as `.m4a` in `Music\YMusic`, played from the file afterwards.
- YouTube sign-in (Google's page in a web view, or an imported cookie export): library, likes,
  playlists, subscriptions, comments.
- Play again (recent queues), details and comments, sharing.
- Themes and accent, content language and region, stable volume, segment skipping through the public
  SponsorBlock service (hashed lookup).
- Opus audio (YouTube's better stream), falling back to AAC by itself if the phone cannot decode it.

- Local library: the phone's own music by song, album, artist, genre and folder, with local playlists
  (create, arrange, back up, restore, import .m3u/.wpl) and automatic ones.
- Equalizer (ten bands, presets), bass, stereo width, volume trim, speed and pitch, using YMusic's own
  effects code.
- Download options: M4A, MP3 (encoded on the phone with LAME) or Opus, quality, file name, and a
  checklist for playlists and albums. An interrupted or paused download carries on where it stopped.
- YouTube links: paste one into search or share it to YMusic from another app.
- Arrange the queue by dragging; captions on the now-playing page.

This is a music app first. Video is a secondary feature: it is off by default, and can be turned on
from the now-playing menu or Settings (H.264, up to 720p, tap for full screen). Songs played from the
phone stay audio only. Known limit: with video on, the app keeps streaming the picture when the screen
is off or the app is in the background; it does not drop to audio by itself, so turn video off to save
data.

Not done yet: custom home feeds. Left out on
purpose: Ymix, remote play, device linking, the YMusic account, donations and telemetry, which all
depend on upstream's own server.

## Layout

| Path | What it is |
| --- | --- |
| `native/` | Build glue for `ymqjs.dll`: YMusicV4's `quickjs/native` sources compiled for Windows with clang-cl. |
| `src/YMusic.Core/Engine` | The pipe transport and JS runtime wrapper (after YMusicV4's `desktopRust/crates/ym-quickjs`). |
| `src/YMusic.Core/Host` | The host protocols the bundles call: HTTP, cookies, cache, settings, logging (after `ym-engine`). |
| `src/YMusic.Core/Media` | The Media Source host: fragmented MP4 and WebM demuxers, buffered ranges, eviction (after `mse/native/mse_host.c`). |
| `src/YMusic.W10M` | The UWP app: MediaStreamSource output, play queue, pages. |
| `test/HostTest` | PC harness: boots the bundles against the host, prints a feed, records what the player appends. |
| `test/OutputTest` | PC harness that plays a video's audio through the app's own output class. |

## Building

Needs Visual Studio 2022 with the UWP workload and the ARM (UWP) MSVC tools, Windows SDK 10.0.15063
(ARM libraries) and 10.0.22621 (headers), LLVM/clang-cl, Git Bash, and a YMusicV4 checkout with its
engine bundles built:

    cd YMusicV4
    gradlew :engine-js:closureJs :engine-js:closurePlayerJs

Then:

    .\tools\build.ps1 -Upstream <path to YMusicV4>

which builds `ymqjs.dll` for ARM, the app with .NET Native, and writes a signed `YMusic_ARM.appx`
with its framework packages in `Dependencies\arm`. `tools\build-native.sh` reads `YMW_LLVM`,
`YMW_VC` and `YMW_SDK` when the tools are not where it expects them.

MP3 downloads need `ymlame.dll`: unpack the LAME 3.100 source into `build\lame\lame-3.100` (or
point `YMW_LAME_DIR` at it) and run `tools/build-lame.sh arm` once before `build.ps1`.

The engine bundles were last built from YMusicV4 4.0.30 (commit 5a98844).

## License

GNU General Public License, version 3 (see `LICENSE`), the license of YMusic, whose engine, QuickJS
patches and host design this port builds on. QuickJS itself is MIT (Fabrice Bellard, Charlie Gordon).
