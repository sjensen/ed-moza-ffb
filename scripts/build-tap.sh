#!/usr/bin/env bash
# Build EdMoza.Tap (dinput8.dll) with zig as a cross compiler - no MSVC required.
#   ./scripts/build-tap.sh            -> dist/tap/dinput8.dll
# Set ZIG to override the zig binary.
set -euo pipefail
cd "$(dirname "$0")/.."

ZIG="${ZIG:-$HOME/tmp/zig-linux-x86_64-0.13.0/zig}"
[ -x "$ZIG" ] || { echo "zig not found at $ZIG (set ZIG=...)"; exit 1; }

mkdir -p dist/tap
"$ZIG" cc -target x86_64-windows-gnu -shared -O2 -DNDEBUG \
  -o dist/tap/dinput8.dll \
  src/EdMoza.Tap/tap.c \
  third_party/minhook/src/buffer.c \
  third_party/minhook/src/hook.c \
  third_party/minhook/src/trampoline.c \
  third_party/minhook/src/hde/hde64.c \
  -Ithird_party/minhook/include -Ithird_party/minhook/src \
  src/EdMoza.Tap/dinput8.def \
 

ls -lh dist/tap/dinput8.dll
