#!/usr/bin/env bash
# Builds LAME 3.100 (the mp3 encoder, LGPL) as ymlame.dll, a UWP DLL, for mp3 downloads.
#   tools/build-lame.sh arm|x64desk
# YMW_LAME_DIR = an unpacked lame-3.100 source tree (default build/lame/lame-3.100; the source is
# https://sourceforge.net/projects/lame/files/lame/3.100/lame-3.100.tar.gz).
set -euo pipefail
ARCH="${1:-arm}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
LAME="${YMW_LAME_DIR:-$ROOT/build/lame/lame-3.100}"
LLVM="${YMW_LLVM:-/g/LLVM/clang+llvm-20.1.8-x86_64-pc-windows-msvc/bin}"
VC="${YMW_VC:-$(ls -d "/c/Program Files/Microsoft Visual Studio/2022/"*/VC/Tools/MSVC/* | tail -1)}"
SDK="${YMW_SDK:-/c/Program Files (x86)/Windows Kits/10}"
SDKV="${YMW_SDK_VERSION:-10.0.22621.0}"
case "$ARCH" in
  arm) TRIPLE=thumbv7-pc-windows-msvc; SDKV_LIB="${YMW_SDK_LIB:-10.0.15063.0}"; RT=OneCore.lib ;;
  x64desk) TRIPLE=x86_64-pc-windows-msvc; DESK=1; SDKV_LIB="${YMW_SDK_LIB:-$SDKV}"; RT="" ;;
  *) echo "arch: arm or x64desk" >&2; exit 2 ;;
esac
[ -f "$LAME/include/lame.h" ] || { echo "$LAME is not a LAME source tree" >&2; exit 1; }
w() { cygpath -m "$1"; }
LIBARCH="${ARCH%desk}"
OUT="$ROOT/build/native/$ARCH/lame"
mkdir -p "$OUT"
export INCLUDE="$(w "$VC/include");$(w "$SDK/Include/$SDKV/ucrt");$(w "$SDK/Include/$SDKV/shared");$(w "$SDK/Include/$SDKV/um")"
if [ -n "${DESK:-}" ]; then export LIB="$(w "$VC/lib/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/ucrt/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/um/$LIBARCH")"; else export LIB="$(w "$VC/lib/$LIBARCH/store");$(w "$VC/lib/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/ucrt/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/um/$LIBARCH")"; fi
# LAME ships configMS.h as the config.h for Microsoft compilers.
cp "$LAME/configMS.h" "$OUT/config.h"
export MSYS2_ARG_CONV_EXCL='*' MSYS_NO_PATHCONV=1
OBJS=()
SRCS=("$LAME"/libmp3lame/*.c)
# On x86 configMS.h turns on the SSE quantizer, which lives in its own file.
[ "$ARCH" = arm ] || SRCS+=("$LAME/libmp3lame/vector/xmm_quantize_sub.c")
for src in "${SRCS[@]}"; do
  o="$OUT/$(basename "${src%.c}").obj"
  if [ ! -f "$o" ] || [ "$src" -nt "$o" ] || [ "$0" -nt "$o" ]; then
    echo "cc $(basename "$src")"
    "$LLVM/clang-cl.exe" --target=$TRIPLE /nologo /c /O2 /MD /GS- -Wno-everything \
      /DHAVE_CONFIG_H /D_CRT_SECURE_NO_WARNINGS /D_CRT_NONSTDC_NO_DEPRECATE /DWIN32 /DNDEBUG \
      /DWINAPI_FAMILY=WINAPI_FAMILY_DESKTOP_APP /D_WIN32_WINNT=0x0A00 \
      /I"$(w "$OUT")" /I"$(w "$LAME/include")" /I"$(w "$LAME/libmp3lame")" /I"$(w "$LAME/mpglib")" \
      /Fo"$(w "$o")" "$(w "$src")"
  fi
  OBJS+=("$(w "$o")")
done
cat > "$OUT/ymlame.def" <<'DEF'
LIBRARY ymlame
EXPORTS
    lame_init
    lame_set_in_samplerate
    lame_set_num_channels
    lame_set_brate
    lame_set_quality
    lame_set_VBR
    lame_set_VBR_q
    lame_set_VBR_mean_bitrate_kbps
    lame_set_write_id3tag_automatic
    lame_set_bWriteVbrTag
    lame_init_params
    lame_encode_buffer_interleaved
    lame_encode_buffer
    lame_encode_flush
    lame_get_lametag_frame
    lame_close
    get_lame_version
DEF
if [ -n "${DESK:-}" ]; then LINKMODE=""; SYSLIBS="kernel32.lib"; else LINKMODE="/APPCONTAINER /nodefaultlib:kernel32.lib"; SYSLIBS="WindowsApp.lib"; fi
echo "link ymlame.dll ($ARCH)"
"$LLVM/lld-link.exe" /nologo /dll /out:"$(w "$ROOT/build/native/$ARCH/ymlame.dll")" /def:"$(w "$OUT/ymlame.def")" \
  $LINKMODE /opt:ref /opt:icf "${OBJS[@]}" $SYSLIBS msvcrt.lib vcruntime.lib ucrt.lib ${RT:-}
ls -la "$ROOT/build/native/$ARCH/ymlame.dll"
