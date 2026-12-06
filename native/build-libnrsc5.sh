#!/usr/bin/env bash
# Called by Build-Libnrsc5.ps1 inside MSYS2 MINGW64. Same CMake options as
# FM-DX-Windows-Portable/scripts/build-nrsc5-msys2.sh, plus the already patched faad2.
set -euo pipefail
export PATH="/mingw64/bin:/usr/bin:$PATH"

src="$(cygpath -u "$NRSC5_SRC")"
out="$(cygpath -u "$NRSC5_BUILD")"
faad="$(cygpath -m "$NRSC5_FAAD")"

cmake -S "$src" -B "$out" -G "MSYS Makefiles" \
  -D USE_STATIC=OFF \
  -D USE_SYSTEM_LIBUSB=ON \
  -D USE_SYSTEM_RTLSDR=ON \
  -D USE_SYSTEM_LIBAO=ON \
  -D USE_SYSTEM_FFTW=ON \
  -D USE_SSE=ON \
  -D CMAKE_BUILD_TYPE=Release \
  -D INSTALLED_FAAD_IS_PATCHED=ON \
  -D "FAAD2_INCLUDE_DIRS=$faad/include" \
  -D "FAAD2_LIBRARIES=$faad/lib/libfaad_hdc.a" \
  -D "FAAD2_LIBRARY=$faad/lib/libfaad_hdc.a"

cmake --build "$out" --target nrsc5 --parallel 4
