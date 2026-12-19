<h1 align="center">FrameCover</h1>

<p align="center">Set MP4 and WMV covers or remux a TS video to a new MP4 with the frame you choose.</p>

<p align="center">
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.5.0/FrameCover-1.5.0-win-x64.zip"><strong>Download for Windows x64 · v1.5.0</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/tag/v1.5.0">Release notes</a> &nbsp;·&nbsp;
  <a href="README.md">简体中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/dark.png">
    <img src="docs/light.png" alt="FrameCover showing a lake at sunset, a filmstrip timeline and frame controls" width="980">
  </picture>
</p>

FrameCover is a Windows utility for embedding a video frame as MP4 or WMV artwork. Scrub the filmstrip, then move by **1, 5 or 10 frames** with the arrow keys. It updates MP4 and sufficiently padded WMV headers in place without re-encoding. The editor closes after verification and leaves your default player unchanged. The UI is in Simplified Chinese.

[Dark mode](docs/dark.png) · [Light mode](docs/light.png) · [Test notes](docs/TESTS.md) · [Changelog](CHANGELOG.md)

## Install

> **Back up important videos first.** FrameCover updates MP4 and WMV files in place. [TS export](#ts-export) creates a new MP4. The installer scripts and app are unsigned. Check your download against the [SHA-256 checksums](https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.5.0/SHA256SUMS.txt).

1. Use Windows x64 with the [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0). Extract the entire Windows package and run `Install.cmd`. It prefers `D:\Programs\FrameCover` and otherwise uses the current user's local programs directory.
2. Setup checks for a matching local libmpv. If absent, it asks before downloading the upstream archive (about 109 MiB) and checks both SHA-256 digests. If FFmpeg and FFprobe are missing, setup also asks to download their archive (about 114 MiB). For offline installation place the [pinned DLL and both executables](THIRD-PARTY.md) next to `Install.cmd`. You do not need to install a media player.
3. Right-click an MP4 or WMV and choose **设置视频封面**. On Windows 11 try “Show more options”. You can also drop a file onto the window or press Ctrl+O.
4. Scrub the filmstrip. Releasing the mouse keeps the last frame previewed during the drag. A quick click without a decoded preview seeks to the chosen time. Pause and press **设为封面** or Enter to save and close. Failed writes keep the window open. **恢复自动** removes embedded artwork after confirmation and leaves the editor open. This cannot bring back replaced artwork.

The top toolbar switches themes. F1 shows shortcuts. Space toggles silent playback. Arrow keys move by 1, 5 or 10 frames (default 10). Ctrl+arrows or the mouse wheel over the strip move one frame. Shift+arrows move one second. Page Up and Page Down browse MP4, WMV and TS files in the folder.

## Before editing

**WMV files** store the selected JPEG in the ASF `WM/Picture` attribute. If the header needs more space, FrameCover asks before creating a full temporary copy in the same folder. Declining leaves the file unchanged. The output is verified before replacement and reserves 256 KiB of padding. Encrypted files, ambiguous artwork and unsupported index layouts are rejected. To see embedded art in Explorer, enable WMV and cover art in Icaros.

FrameCover updates MP4 metadata **in place**. Back up important videos first. The selected frame becomes a JPEG up to 1280 pixels on its longer side in `moov/udta/meta/ilst/covr`. No audio or video re-encoding is involved. The index can move to the end of the file if there is insufficient space, affecting web fast start. FrameCover preserves up to 4 KiB of padding after the final explicitly sized top-level box (such as `moov`, `mdat` or `free`). The padding must consist entirely of zero bytes or entirely of ASCII whitespace (spaces, tabs, CR and LF). Only standard local MP4 layouts are supported. Fragmented files, unusual metadata and indexes over 128 MiB may be rejected. Complex timelines can affect stepping.

Keep the writable installation folder and its `Recovery` records after an interruption. Reopen the original path using the same installation. Stop editing if recovery refuses the file. The records are not backups. Explorer may need a refresh or a thumbnail provider that reads embedded art, such as [Icaros](https://github.com/Xanashi/Icaros).

Run `Uninstall.cmd` in the installed folder to remove the app and its shell entries. Settings and previously embedded artwork are retained.

## TS export

FrameCover uses the [pinned FFmpeg and FFprobe tools](THIRD-PARTY.md) for TS export. Right-click a local TS video or drag it into FrameCover. Pick a frame and choose **另存 MP4**. The original TS is read-only. Existing files are never overwritten. Press Esc to cancel.

Export requires space for a complete MP4. Compatible audio and video streams are copied without re-encoding. FrameCover checks the program layout, streams, packet counts, MP4 structure and JPEG cover before publishing the output. Only single-program TS with one video and zero or more supported audio tracks is accepted. Separate subtitles, data streams, encrypted packets and unsupported layouts stop the export.

## Build and test

Use .NET 10 SDK on Windows x64. For tests, put FFmpeg and FFprobe next to libmpv or pass their directory with `-FFmpegDirectory`. From the source directory in PowerShell run

```powershell
.\scripts\Build.ps1
.\scripts\Test.ps1 -LibMpv 'E:\Dependencies\libmpv-2.dll'
```

Find the package in `artifacts`. In the extracted package run `.\Setup.ps1 -Destination 'E:\Apps\FrameCover' -Portable` for an installation without shell entries. A writable directory is required for settings and recovery.

Licensed under [GPL-3.0-or-later](LICENSE). See [third-party notes](THIRD-PARTY.md) before distribution.
