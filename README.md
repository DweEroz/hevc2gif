# Hevc2Gif

Batch-converts videos to GIF, animated WebP or WebM on Windows: drop the files into the window, click "Start".

[Version française](README.fr.md)

Built for short HEVC clips (screen recordings, interface animations), it accepts anything ffmpeg can read.

![Hevc2Gif window](preview.png)

## Download

Get `Hevc2Gif-x.y.z.zip` from the [releases](https://github.com/DweEroz/hevc2gif/releases/latest) page and extract it into a folder. The archive contains `Hevc2Gif.exe` and gifsicle. If ffmpeg is missing, Hevc2Gif offers to install it on first launch.

The executable is not signed: on first launch, Windows may show a SmartScreen warning.

## Usage

1. Run `Hevc2Gif.exe`.
2. Drop videos or whole folders into the window.
3. Click "Start".

Converted files are written next to each video, or into a single folder of your choice. Settings are remembered from one session to the next.

Double-clicking a finished row opens the folder of the converted file; on a failed row, it shows the full error message.

The interface is in French when Windows is in French, and in English otherwise. To force a language, launch `Hevc2Gif.exe --lang en` or `Hevc2Gif.exe --lang fr` (from a shortcut, for instance).

## Which format to pick

| Format | What it is | Size on the example below | Use it when |
|---|---|---|---|
| GIF | Animated image, 256 colours | 1.46 MB | The destination only accepts GIFs. |
| Animated WebP | Animated image, full colour | 0.62 MB | The destination accepts WebP images but not videos. It is inserted like an image. |
| WebM | VP9 video, no sound | 0.11 MB | The destination accepts videos. It is inserted with a `<video autoplay loop muted playsinline>` tag. |

Example: a 3.8 s interface recording, 1500 × 800 at 60 frames/s (2.66 MB in HEVC), converted at 25 frames/s, full width, Balanced quality. The WebM kept at 60 frames/s weighs 0.19 MB.

Each format is encoded straight from the source video, never from an intermediate GIF.

On the browser side, WebM plays in Safari on Mac since 2021, but on iPhone and iPad only from iOS 17.4 (March 2024).

## Settings

| Setting | Values | Effect |
|---|---|---|
| Format | GIF, Animated WebP, WebM | See above. |
| Width | Original, or a number of pixels | Shrinks the video, never enlarges it. This is the setting with the biggest effect on file size. |
| Frames/s | Original, or 10 to 50 | Never more than the source frame rate. For GIF, "Original" is capped at 50: above that, browsers slow GIFs down. |
| Quality | Maximum, Balanced, Smallest | GIF: dithering method (error diffusion, ordered pattern, none). WebP: quality 90, 80, 65. WebM: crf 24, 32, 40. |
| Compression | None, Light, Medium, Strong | GIF only: lossy shrinking by gifsicle. "Light" stays invisible to the eye, the higher levels can leave trails on flat backgrounds. |

Rough GIF sizes, on the same example:

| Quality | No compression | Light compression |
|---|---|---|
| Maximum | 2.58 MB | 1.71 MB |
| Balanced | 2.34 MB | 1.46 MB |
| Smallest | 2.11 MB | 1.40 MB |

These figures depend heavily on the content: filmed or very detailed footage gives much larger GIFs than an interface made of flat colours.

## Requirements

- Windows 10 or 11 (.NET Framework 4 is already there).
- [ffmpeg](https://ffmpeg.org/). If it is missing, Hevc2Gif says so at launch and offers to install it with winget (`winget install Gyan.FFmpeg`). By hand: that same command, or `ffmpeg.exe` and `ffprobe.exe` placed next to the executable.
- [gifsicle](https://www.lcdf.org/gifsicle/), optional, for the "Compression" setting. It ships in the release archive. When building yourself, download the [Windows port](https://eternallybored.org/misc/gifsicle/) and put `gifsicle.exe` next to `Hevc2Gif.exe`. Without it, the setting is simply disabled.

## Building

Double-click `build.bat`. It uses the C# compiler that ships with Windows: nothing to install.

The whole program is one file, `Hevc2Gif.cs`. Its comments are in French.

To assemble a release archive (executable, gifsicle, licences), with `gifsicle.exe` placed at the root of the repository:

```
powershell -ExecutionPolicy Bypass -File dist\package.ps1 -Version 1.0.0
```

## How it works

For each video:

1. ffprobe reads the frame rate and the colour type. An HDR source is tone-mapped to SDR.
2. For GIF, a first ffmpeg pass computes a 256-colour palette over the whole video, a second one encodes the GIF with that palette, then gifsicle shrinks the result if the setting asks for it.
3. For animated WebP and WebM, a single ffmpeg pass encodes the file (libwebp, or constant-quality VP9).
4. The file is moved into place once it is fully written: an existing file is never replaced by an incomplete one, and a source video is never overwritten.

Several videos are processed in parallel (up to 8, depending on the processor).

## Licence

[Mozilla Public License 2.0](LICENSE).

ffmpeg and gifsicle are third-party tools, each under its own licence. No binary is committed to this repository.

The release archive contains gifsicle, under the [GNU General Public License version 2](dist/gifsicle-LICENCE.txt); its source code is attached to every release. Hevc2Gif runs it as a separate program.
