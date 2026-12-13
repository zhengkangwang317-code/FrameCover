# Third-party components

FrameCover's application, XAML, original icons, scripts and test fixtures are distributed under GPL-3.0-or-later. See [LICENSE](LICENSE). This program comes without warranty.

## libmpv

The Windows package excludes libmpv. The installer accepts a pinned local DLL or, after an explicit prompt, retrieves [mpv.net v7.1.2.0 portable x64](https://github.com/mpvnet-player/mpv.net/releases/tag/v7.1.2.0) directly from upstream and extracts only libmpv-2.dll.

- Archive SHA-256 `33cba35bc6a8ebbb441a68cb9f3d26c366a2457f6a969ce50b95b0e7dd163431`
- Library SHA-256 `44af8b7f5ff45cf50db49b9866fe9238e84c4d935122576c4c6f7ce859226e8a`
- Reported mpv version `0.41.0-60-g85bf9f4ff`
- [mpv copyright and build-specific licensing](https://github.com/mpv-player/mpv/blob/master/Copyright)
- [mpv source](https://github.com/mpv-player/mpv) and [FFmpeg licensing](https://ffmpeg.org/legal.html)

mpv defaults to GPL-2.0-or-later. Do not assume this binary is an LGPL-only build. The hashes identify the files. Before redistributing a bundled build, verify the build flags, dependencies, notices, license compatibility and corresponding source including build scripts. Do not redistribute an installed folder as the release package.

## Runtime and Explorer

[.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) for Windows x64 is installed separately. [Icaros](https://github.com/Xanashi/Icaros) is an optional Explorer thumbnail provider. Neither is shipped here. No other player is required.
