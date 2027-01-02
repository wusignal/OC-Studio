OC Studio 3.5.0 — FFmpeg 9.1 (LGPL 2.1 or later)

Upstream: https://ffmpeg.org/releases/ffmpeg-9.1.tar.xz
SHA-256: 1a4d394ae63d190a526cd052eb4415c156b5c5e2df37efab41a7de0b8fde2433
License: FFmpeg-LICENSE.txt. zlib: zlib-LICENSE.txt.

This build is not the former GPL full executable. It uses FFmpeg without
--enable-gpl or --enable-nonfree. The application loads OCStudio.Media.dll
at run time in a separate worker. No FFmpeg networking or capture devices.
The original sources, exact configuration and two front-end changes can
be reconstructed by running bash Codec/build-media.sh in MSYS2 UCRT64.
The script exports the command entry point as oc_convert and suppresses
re-parsing the host's UTF-16 command line. It links the front end and
FFmpeg libraries into a DLL with zlib and the Windows system libraries.

To modify or replace the library, use a local checkout, modify the script
after the archive check, rebuild the DLL, then run build.cmd. Any ABI-
compatible substitute can also be placed at Codec/OCStudio.Media.dll
before rebuilding. The project's own license does not apply to FFmpeg,
zlib or their modifications. The rights to modify the library and reverse
engineer for debugging those modifications are not restricted.
