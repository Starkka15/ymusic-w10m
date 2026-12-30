#!/usr/bin/env bash
# Builds ymqjs.dll (YMusicV4's QuickJS core + pipe transport + MSE trampolines) as a UWP DLL.
#   tools/build-native.sh arm|x64|x64desk   (x64desk: a plain desktop DLL for test/HostTest)
# YMUSIC_V4_DIR = the YMusicV4 checkout (default H:/YMusicV4-src).
set -euo pipefail
ARCH="${1:-arm}"
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
V4="${YMUSIC_V4_DIR:-/h/YMusicV4-src}"
LLVM="${YMW_LLVM:-/g/LLVM/clang+llvm-20.1.8-x86_64-pc-windows-msvc/bin}"
VC="${YMW_VC:-$(ls -d "/c/Program Files/Microsoft Visual Studio/2022/"*/VC/Tools/MSVC/* | tail -1)}"
SDK="${YMW_SDK:-/c/Program Files (x86)/Windows Kits/10}"
SDKV="${YMW_SDK_VERSION:-10.0.22621.0}"
case "$ARCH" in
  arm) TRIPLE=thumbv7-pc-windows-msvc; SDKV_LIB="${YMW_SDK_LIB:-10.0.15063.0}"; RT=OneCore.lib ;;
  x64desk) TRIPLE=x86_64-pc-windows-msvc; DESK=1; SDKV_LIB="${YMW_SDK_LIB:-$SDKV}"; RT="$(cygpath -m "${YMW_LLVM:-/g/LLVM/clang+llvm-20.1.8-x86_64-pc-windows-msvc/bin}/../lib/clang/20/lib/windows/clang_rt.builtins-x86_64.lib")" ;;
  x64) TRIPLE=x86_64-pc-windows-msvc; SDKV_LIB="${YMW_SDK_LIB:-$SDKV}"; RT="$(cygpath -m "$(dirname "$0")")"; RT="$(cygpath -m "${YMW_LLVM:-/g/LLVM/clang+llvm-20.1.8-x86_64-pc-windows-msvc/bin}/../lib/clang/20/lib/windows/clang_rt.builtins-x86_64.lib")" ;;
  *) echo "arch: arm or x64" >&2; exit 2 ;;
esac
w() { cygpath -m "$1"; }
LIBARCH="${ARCH%desk}"
NATIVE="$V4/quickjs/native"
OUT="$ROOT/build/native/$ARCH"
mkdir -p "$OUT"
export INCLUDE="$(w "$VC/include");$(w "$SDK/Include/$SDKV/ucrt");$(w "$SDK/Include/$SDKV/shared");$(w "$SDK/Include/$SDKV/um")"
if [ -n "${DESK:-}" ]; then export LIB="$(w "$VC/lib/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/ucrt/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/um/$LIBARCH")"; else export LIB="$(w "$VC/lib/$LIBARCH/store");$(w "$VC/lib/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/ucrt/$LIBARCH");$(w "$SDK/Lib/$SDKV_LIB/um/$LIBARCH")"; fi
SRC=(quickjs/quickjs.c quickjs/cutils.c quickjs/libregexp.c quickjs/libunicode.c quickjs/dtoa.c
     quickjs_native.c quickjs_json.c quickjs_pipe.c quickjs_hostfn.c quickjs_web.c quickjs_mse.c)
# The Microsoft ABI makes an enum bit-field signed: a 3-bit JSClosureTypeEnum holding 4..7 reads back
# negative and js_closure2 aborts. Build from a patched copy; the YMusicV4 checkout stays as it is.
PATCHED="$OUT/src"
mkdir -p "$PATCHED/quickjs"
if [ ! -f "$PATCHED/quickjs/quickjs.c" ] || [ "$NATIVE/quickjs/quickjs.c" -nt "$PATCHED/quickjs/quickjs.c" ]; then
  grep -q 'JSClosureTypeEnum closure_type : 3;' "$NATIVE/quickjs/quickjs.c" || { echo "quickjs.c: closure_type bit-field not found (re-check the patch)" >&2; exit 1; }
  sed 's/JSClosureTypeEnum closure_type : 3;/unsigned closure_type : 3;/' "$NATIVE/quickjs/quickjs.c" > "$PATCHED/quickjs/quickjs.c"
fi
OBJS=()
export MSYS2_ARG_CONV_EXCL='*' MSYS_NO_PATHCONV=1
cc() {
  "$LLVM/clang-cl.exe" --target=$TRIPLE /nologo /c /O2 /Z7 /MD /GS- -Wno-everything \
    /D_CRT_SECURE_NO_WARNINGS /D_CRT_NONSTDC_NO_DEPRECATE /DCONFIG_VERSION=\"2026-06-04\" /D_GNU_SOURCE \
    /DWINAPI_FAMILY=WINAPI_FAMILY_DESKTOP_APP /D_WIN32_WINNT=0x0A00 \
    -funsigned-char /FI"$(w "$ROOT/native/compat/ymw_compat.h")" \
    /I"$(w "$ROOT/native/compat")" /I"$(w "$NATIVE/quickjs")" /I"$(w "$NATIVE")" "$@"
}
for s in "${SRC[@]}"; do
  o="$OUT/$(basename "${s%.c}").obj"
  if [ ! -f "$o" ] || [ "$NATIVE/$s" -nt "$o" ] || [ "$0" -nt "$o" ]; then
    echo "cc $s"
    in="$NATIVE/$s"; [ -f "$PATCHED/$s" ] && in="$PATCHED/$s"
    cc /Fo"$(w "$o")" "$(w "$in")"
  fi
  OBJS+=("$(w "$o")")
done
# YMusicV4's audio effects (equalizer, bass, virtualizer, preamp, pitch), used by the app's audio effect.
o="$OUT/audio_fx.obj"
if [ ! -f "$o" ] || [ "$V4/mse/native/audio_fx.c" -nt "$o" ] || [ "$0" -nt "$o" ]; then
  echo "cc audio_fx.c"
  cc /I"$(w "$V4/mse/native")" /Fo"$(w "$o")" "$(w "$V4/mse/native/audio_fx.c")"
fi
OBJS+=("$(w "$o")")
o="$OUT/ymw_glue.obj"
cc /Fo"$(w "$o")" "$(w "$ROOT/native/ymw_glue.c")"
OBJS+=("$(w "$o")")
if [ -n "${DESK:-}" ]; then LINKMODE=""; SYSLIBS="kernel32.lib"; else LINKMODE="/APPCONTAINER /nodefaultlib:kernel32.lib"; SYSLIBS="WindowsApp.lib"; fi
echo "link ymqjs.dll ($ARCH)"
"$LLVM/lld-link.exe" /nologo /dll /out:"$(w "$OUT/ymqjs.dll")" /def:"$(w "$ROOT/native/ymqjs.def")" \
  $LINKMODE /opt:ref /opt:icf /debug /pdb:"$(w "$OUT/ymqjs.pdb")" \
  \
  "${OBJS[@]}" $SYSLIBS msvcrt.lib vcruntime.lib ucrt.lib ${RT:-}
ls -la "$OUT/ymqjs.dll"
"$LLVM/llvm-readobj.exe" --coff-imports "$(w "$OUT/ymqjs.dll")" | grep "Name:" | sort -u
