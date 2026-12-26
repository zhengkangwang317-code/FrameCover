<h1 align="center">FrameCover</h1>

<p align="center">Set MP4, MKV and WMV covers or remux fragmented MP4 and TS videos without re-encoding.</p>

<p align="center">
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.9.4/FrameCover-1.9.4-win-x64.zip"><strong>Download for Windows x64 · v1.9.4</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/tag/v1.9.4">Release notes</a> &nbsp;·&nbsp;
  <a href="README.md">简体中文</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/dark.png">
    <img src="docs/light.png" alt="FrameCover showing a lake at sunset, a filmstrip timeline and frame controls" width="980">
  </picture>
</p>

FrameCover is a Windows utility for embedding a video frame as MP4, MKV or WMV artwork. Scrub the filmstrip, then move by **1, 5 or 10 frames** with the arrow keys. It edits regular MP4, MKV and sufficiently padded WMV files in place without re-encoding. The editor closes after verification and leaves your default player unchanged. The UI is in Simplified Chinese.

[Dark mode](docs/dark.png) · [Light mode](docs/light.png) · [Test notes](docs/TESTS.md) · [Changelog](CHANGELOG.md)

## Install

**FrameCover 1.9.4** detects MP4, MKV, WMV and MPEG-TS by content. Drag in files with missing or incorrect extensions, or select the last filter in the file picker. Explorer integration and folder navigation still use the four usual extensions.

For a TS file named `example.mp4`, the status reads **TS → MP4**. With overwrite enabled the verified MP4 takes the original name after successful recycling. Otherwise the new file is `example (封面).mp4`, with a number added if needed. Native cover edits preserve the filename.

> **Back up important videos first.** FrameCover edits regular MP4, MKV and WMV files directly. [Remuxing](#remuxing) a fragmented MP4, TS or supported `mdta` file with the overwrite option enabled creates a new MP4 and **sends the original to the Recycle Bin after verification by default**. Clear **覆盖原文件** to keep both files. The installer scripts and app are unsigned. Check your download against the [SHA-256 checksums](https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.9.4/SHA256SUMS.txt).

1. Use Windows x64 with the [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0). Extract the entire Windows package and run `Install.cmd`. It prefers `D:\Programs\FrameCover` and otherwise uses the current user's local programs directory.
2. Setup checks for a matching local libmpv. If absent, it asks before downloading the upstream archive (about 109 MiB) and checks both SHA-256 digests. If FFmpeg and FFprobe are missing, setup also asks to download their archive (about 114 MiB). For offline installation place the [pinned DLL and both executables](THIRD-PARTY.md) next to `Install.cmd`. You do not need to install a media player.
3. Right-click an MP4, MKV or WMV and choose **设置视频封面**. On Windows 11 try “Show more options”. You can also drop a file onto the window or press Ctrl+O.
4. Scrub the filmstrip. Releasing the mouse keeps the last frame previewed during the drag. A quick click without a decoded preview seeks to the chosen time. Pause and press Enter to save and close. For fragmented MP4 or TS, check the **覆盖原文件** setting first. Failed writes keep the window open. **恢复自动** removes embedded artwork after confirmation and leaves the editor open. This cannot bring back replaced artwork.

The top toolbar switches themes. F1 shows shortcuts. Space toggles silent playback. Arrow keys move by 1, 5 or 10 frames (default 10). Ctrl+arrows or the mouse wheel over the strip move one frame. Shift+arrows move one second. Page Up and Page Down browse MP4, MKV, WMV and TS files in the folder.

## Before editing

**MP4 with keyed metadata** keeps the original `mdta` box intact at movie level. The JPEG cover is stored separately under `moov/udta/meta/ilst/covr`. The editor verifies the original key and value bytes after saving. Supported file-level metadata and layouts without safe index growth can use verified stream-copy remuxing. Clear **覆盖原文件** to keep the source. If a capacity issue only becomes apparent after encoding the cover, the editor offers to save a separate MP4. Invalid key tables, ambiguous binary artwork, locks and pending recovery records stop the operation.

**MKV files** store the selected JPEG as a native `cover.jpg` attachment. The editor updates the seek table and reuses or relocates the attachment area without moving media clusters. It preserves the original format, subtitles, chapters and other attachments. Use **恢复自动** to remove the current cover. Keep the original path and the installation directory’s `Recovery` records after an interruption. Unsupported layouts include unknown lengths, ambiguous cover sets and insufficient index space. The attachment area is limited to 64 MiB and artwork to 8 MiB. Enable MKV and embedded covers in Icaros for Explorer thumbnails.

**WMV files** store the selected JPEG in the ASF `WM/Picture` attribute. If the header needs more space, FrameCover asks before creating a full temporary copy in the same folder. Declining leaves the file unchanged. The output is verified before replacement and reserves 256 KiB of padding. Starting with 1.9.3, a fixed-packet ASF Index Object can coexist with Simple Index Objects. An all-zero simple index file ID requires valid packet ranges and ordering. If a full index is present, the corresponding keyframe positions must also agree. Conflicting IDs, encrypted files, ambiguous artwork, unsupported layouts and index data over 32 MiB are rejected. To see embedded art in Explorer, enable WMV and cover art in Icaros.

FrameCover updates regular MP4 metadata **in place**. Back up important videos first. The selected frame becomes a JPEG up to 1280 pixels on its longer side in `moov/udta/meta/ilst/covr`. No audio or video re-encoding is involved. The index can move to the end of the file if there is insufficient space, affecting web fast start. FrameCover preserves up to 4 KiB of padding after the final explicitly sized top-level box (such as `moov`, `mdat` or `free`). The padding must consist entirely of zero bytes or entirely of ASCII whitespace (spaces, tabs, CR and LF). Starting with 1.9.2, a separate 24-byte trailer of four lines of five ASCII digits each, including an LF after every line, is also preserved byte for byte. Fragmented MP4 files use a separate remuxing process. Unusual metadata and indexes over 128 MiB may be rejected. Complex timelines can affect stepping.

Keep the writable installation folder and its `Recovery` records after an interruption. Reopen the original path using the same installation. Stop editing if recovery refuses the file. The records are not backups. Explorer may need a refresh or a thumbnail provider that reads embedded art, such as [Icaros](https://github.com/Xanashi/Icaros).

Run `Uninstall.cmd` in the installed folder to remove the app and its shell entries. Settings and previously embedded artwork are retained.

## Remuxing

FrameCover uses the [pinned FFmpeg and FFprobe tools](THIRD-PARTY.md) for TS, fragmented MP4 and certain keyed MP4 layouts. Leave **覆盖原文件** checked and press Enter to recycle the original after verification. The new MP4 takes the original MP4 name or the TS name with an MP4 extension. If a separate MP4 exists, choose another name. Clear the checkbox to keep the original and export a separate MP4. Press Esc to cancel. If the volume does not support safe recycling or temporary hard links, both files are retained.

Starting with 1.9.4, TS input can carry MP2 audio. FrameCover checks each MP2 track's compressed byte count and SHA-256 before allowing an MP3 label reported by the MP4 demuxer. Player support varies. To try playback first, clear the overwrite option. If an AVC buffering-period message appears before its SPS and PPS, the tools receive a reordered in-memory prefix only when the complete parameter pair and first IDR are identifiable. Missing parameter sets are never synthesized.

Export requires space for a complete MP4. Compatible audio and video streams are copied without re-encoding. FrameCover checks the program layout, streams, packet counts, MP4 structure and JPEG cover before publishing the output. Fragmented MP4 also gets a per-stream payload hash check. Only one video track and zero or more supported audio tracks are accepted. TS must be single-program. Separate subtitles, data streams, encrypted packets and unsupported layouts stop the export.

## Build and test

Use .NET 10 SDK on Windows x64. For tests, put FFmpeg and FFprobe next to libmpv or pass their directory with `-FFmpegDirectory`. From the source directory in PowerShell run

```powershell
.\scripts\Build.ps1
.\scripts\Test.ps1 -LibMpv 'E:\Dependencies\libmpv-2.dll'
```

Find the package in `artifacts`. In the extracted package run `.\Setup.ps1 -Destination 'E:\Apps\FrameCover' -Portable` for an installation without shell entries. A writable directory is required for settings and recovery.

Licensed under [GPL-3.0-or-later](LICENSE). See [third-party notes](THIRD-PARTY.md) before distribution.
