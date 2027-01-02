#!/usr/bin/env bash
# MSYS2 UCRT64: bash Codec/build-media.sh [local-ffmpeg-9.1.tar.xz]
set -euo pipefail
export LC_ALL=C
[[ ${MSYSTEM:-} == UCRT64 ]] || { echo 'Use MSYS2 UCRT64'; exit 1; }
out=$(cd "$(dirname "$0")" && pwd)
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
src=$work/ffmpeg-9.1.tar.xz
if [[ $# -gt 0 ]]; then cp "$1" "$src"; else
  curl -fsSL --retry 3 https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz -o "$src"
fi
echo "1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433  $src" | sha256sum -c -
tar -xJf "$src" -C "$work"
cd "$work/ffmpeg-9.1"
# The worker supplies UTF-8 argv. Do not parse the .NET host command line.
sed -i 's/^int main(int argc, char \*\*argv)$/__declspec(dllexport) int oc_convert(int argc, char **argv);\n__declspec(dllexport) int oc_convert(int argc, char **argv)/' fftools/ffmpeg.c
sed -i '/^    prepare_app_arguments(&argc, &argv);/d' fftools/cmdutils.c
grep -q 'dllexport.*oc_convert' fftools/ffmpeg.c
./configure --target-os=mingw32 --arch=x86_64 --cc=gcc --disable-autodetect \
  --disable-debug --disable-doc --disable-x86asm --disable-network --disable-avdevice \
  --disable-ffplay --disable-ffprobe --enable-zlib \
  --disable-protocols --enable-protocol=file,pipe --disable-encoders \
  --enable-encoder=png,mjpeg,h264_mf,aac,mpeg4,wmv2,wmav2,pcm_s16le \
  --disable-muxers --enable-muxer=image2pipe,mp4,mov,asf,avi,null,wav \
  --disable-filters --enable-filter=scale,format,aformat,aresample,trim,atrim,transpose,hflip,vflip,null,anull,fps,rotate,pad,setsar,scale2ref \
  --enable-mediafoundation --extra-ldflags=-static --extra-cflags=-O2
grep -q 'CONFIG_H264_MF_ENCODER 1' config_components.h
make -j"${JOBS:-4}" ffmpeg_g.exe LDEXEFLAGS=-shared
strip -s -o OCStudio.Media.dll ffmpeg_g.exe
objdump -p OCStudio.Media.dll > exports.txt
grep 'oc_convert' exports.txt
cp OCStudio.Media.dll "$out/OCStudio.Media.dll"
