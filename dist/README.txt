Hevc2Gif
========

Batch-converts videos to GIF, animated WebP or WebM: drop the files or folders
into the window, pick the format, then click "Start".

Full instructions: https://github.com/DweEroz/hevc2gif

(Version française : LISEZMOI.txt)


Before the first launch
-----------------------

1. Extract the whole archive into a folder (gifsicle.exe must stay next to
   Hevc2Gif.exe).
2. Run Hevc2Gif.exe.
3. If ffmpeg is not installed on the PC, Hevc2Gif says so and offers to
   install it (command "winget install Gyan.FFmpeg"): answer Yes.

Hevc2Gif.exe is not signed: on first launch, Windows may show a SmartScreen
warning ("More info", then "Run anyway").

The interface is in French when Windows is in French, and in English
otherwise. To force a language: Hevc2Gif.exe --lang en (or --lang fr).


Licences
--------

Hevc2Gif is distributed under the Mozilla Public License 2.0: see
LICENSE.txt. Its source code is at https://github.com/DweEroz/hevc2gif.

This archive also contains gifsicle 1.97, a separate piece of software:

  Gifsicle, copyright (C) 1997-2025 Eddie Kohler
  https://www.lcdf.org/gifsicle/

gifsicle.exe is the unmodified 64-bit Windows port by Jernej Simončič
(https://eternallybored.org/misc/gifsicle/). It is distributed under the
GNU General Public License version 2: see gifsicle-LICENCE.txt.

The corresponding source code, gifsicle-1.97.tar.gz, is provided on the same
download page as this archive:
https://github.com/DweEroz/hevc2gif/releases

Hevc2Gif runs gifsicle as a separate program; each keeps its own licence.

ffmpeg is not included in this archive: it is installed separately, by
winget, from the Gyan.FFmpeg package.
