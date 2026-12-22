<h1 align="center">FrameCover</h1>

<p align="center">右键设置 MP4、MKV 和 WMV 封面，支持分片 MP4 和 TS 的无损转封装。</p>

<p align="center">
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.9.0/FrameCover-1.9.0-win-x64.zip"><strong>下载 Windows x64 版 · v1.9.0</strong></a> &nbsp;·&nbsp;
  <a href="https://github.com/zhengkangwang317-code/FrameCover/releases/tag/v1.9.0">发行说明</a> &nbsp;·&nbsp;
  <a href="README.en.md">English</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/dark.png">
    <img src="docs/light.png" alt="FrameCover 视频封面编辑器，包含视频预览、胶片时间轴和帧数切换" width="980">
  </picture>
</p>

FrameCover 是一款 Windows 视频封面工具。拖动时间轴找画面，用方向键按 **1、5 或 10 帧**微调。普通 MP4、MKV 和文件头空间足够的 WMV 支持原地更新封面，音视频无需重新编码。校验成功后窗口自动关闭，原来的默认播放器保持不变。

[深色界面](docs/dark.png) · [浅色界面](docs/light.png) · [测试记录](docs/TESTS.md) · [更新记录](CHANGELOG.md)

## 开始使用

**FrameCover 1.9.0** 会按文件内容识别 MP4、MKV、WMV 和 MPEG-TS。后缀错误或缺失时，可直接拖入文件，或在打开窗口选择「所有文件（按内容识别）」。右键菜单与同目录切换仍按四种常用扩展名筛选。

如果名为 `示例.mp4` 的视频实际是 TS，底部会显示「TS → MP4」。勾选覆盖时，校验并成功回收原件后，新 MP4 使用原文件名。取消勾选则另存为 `示例 (封面).mp4`，重名时自动加序号。直接嵌入封面不会更改扩展名。

**转封装默认会回收源文件。** 处理[分片 MP4 和 TS](#分片-mp4-和-ts-转封装)，或打开后显示「转封装」的 `mdta` 视频时，程序会先生成并校验新的 MP4，再将原件移入回收站。想同时保留两个文件，请取消勾选帧数左侧的「覆盖原文件」。

> **请先备份重要视频。** MP4、MKV 和 WMV 快速保存会直接修改原文件。安装脚本和程序尚未签名，可用 [SHA-256 校验值](https://github.com/zhengkangwang317-code/FrameCover/releases/download/v1.9.0/SHA256SUMS.txt) 核对下载文件。

需要 Windows x64 和 [.NET 10 Desktop Runtime x64](https://dotnet.microsoft.com/download/dotnet/10.0)。当前界面为简体中文，预览静音。无需安装独立播放器。

1. 完整解压 `FrameCover-1.9.0-win-x64.zip`，双击 `Install.cmd`。默认使用 `D:\Programs\FrameCover`，没有 D 盘时使用当前用户本地应用目录。
2. 安装器会检查本机是否有匹配的解码库。没有时，会先征求许可，再从上游下载约 109 MiB 的压缩包并校验。离线安装可先把[指定版本](THIRD-PARTY.md)的 `libmpv-2.dll`、`ffmpeg.exe` 和 `ffprobe.exe` 放在 `Install.cmd` 旁。缺少后两个组件时，安装器还会询问是否下载约 114 MiB 的 FFmpeg 压缩包。
3. 在资源管理器里右键本地 MP4、MKV 或 WMV，选择 **设置视频封面**。也可从开始菜单打开「视频封面」，拖入文件。部分 Windows 11 系统需要展开「显示更多选项」。
4. 拖动下方时间轴，松手保留已显示的画面。第一次解码完成前快速点按会定位到所点位置。暂停后，普通 MP4、MKV 和 WMV 点击 **设为封面**，分片 MP4 和 TS 点击 **转为 MP4** 或 **另存 MP4**。若写入失败，窗口保留并提示原因。

右上角切换深浅主题，程序会记住主题和窗口位置、大小。**恢复自动** 删除内嵌封面并保留窗口。已替换的旧封面无法通过此按钮找回。

## 快捷键

| 操作 | 按键 |
| --- | --- |
| 打开文件、显示快捷键 | Ctrl + O、F1 |
| 播放或暂停 | 空格或单击预览 |
| 后退或前进 | ← 或 →，可选 1、5、10 帧，初始为 10 帧 |
| 微调一帧 | Ctrl + ← / →，或在时间轴滚动滚轮 |
| 移动一秒 | Shift + ← / → |
| 同目录上一个或下一个 MP4、MKV、WMV 或 TS | Page Up / Page Down |
| 保存并关闭、取消 | Enter、Esc |

## 封面存在哪里

FrameCover 将选中的画面保存为 JPEG，最长边不超过 1280 像素。图片直接存进视频文件，音视频无需重新编码。MP4 使用 `moov/udta/meta/ilst/covr`，只更新索引、相邻的预留空间或文件尾部。WMV 使用 `WM/Picture`，详见下方的 [WMV 保存方式](#wmv-保存方式)。

资源管理器是否采用内嵌图片取决于缩略图提供程序和缓存。若封面未更新，先刷新文件夹，再确认启用了缩略图显示。可以单独安装 [Icaros](https://github.com/Xanashi/Icaros) 并开启 MP4 内嵌封面读取。FrameCover 不修改其设置。

### MP4 限制与文件恢复

- 支持常见的 `mdta` 键值元数据。快速保存时原始元数据块存放在 `moov/meta`，封面单独写入 `moov/udta/meta/ilst/covr`。保存、替换和移除封面时核对 `mdta` 原始字节，保留文本型 artwork 标签。
- 已识别的文件级 `mdta`、分片或末尾媒体块未标长度且索引空间不足时，可以转封装为带封面的 MP4。显示「覆盖原文件」时可取消勾选以保留原片。如果选定图片后才发现空间不足，会先询问是否另存并保留原片。转封装会复核压缩音视频数据和原始 `mdta`，其他容器信息及时间基可能改变。
- 遇到损坏的键表、无效键号、独立二进制封面冲突或不兼容的轨道时会停止。文件锁定、更改、写入或恢复失败不会触发转封装。

- 最后一个完整且长度明确的顶层数据块（如 `moov`、`mdat`、`free`）后允许最多 4 KiB 的纯零填充或纯空白（空格、制表符、回车、换行）。两种填充不能混用。保存封面时原样保留。

- **会直接修改原文件**。重要视频请先备份。片头空间不足时索引可能移到片尾，影响网页渐进播放。需要保留 Fast Start 的文件请在副本上操作。
- 原地保存仅适用于普通本地 MP4。分片 MP4 走独立转封装流程。某些特殊元数据布局、超过 128 MiB 的索引和无法解码的文件可能被拒绝。占用中、只读、具有多个硬链接或无法独占写入的文件无法保存。复杂编辑列表和多视频轨可能影响步进精度。
- 原地保存前将待覆盖的原始区域写入安装目录的 `Recovery`。正常完成后自动清理。若异常退出，请保留该目录和视频原路径，使用同一安装位置重新打开，按提示恢复。若校验失败，保留两者并停止写入。此记录不能代替备份。
- 安装在可写目录。窗口和主题设置分别保存在 `window.txt`、`theme.txt`。运行安装目录中的 `Uninstall.cmd` 移除程序、对应的右键菜单和开始菜单快捷方式，保留个人设置。卸载不会移除已经写进视频的封面。

## MKV 内嵌封面

- 在资源管理器中右键本地 MKV 选择「设置视频封面」。选好画面后按 Enter，将 JPEG 作为 [Matroska 附件](https://www.matroska.org/technical/attachments.html)写入原文件。保留 MKV 格式、音视频轨、字幕、章节和其他附件，无需另装 MKVToolNix。
- 优先复用已有附件和相邻预留空间。空间不足时将附件区移到文件末尾，更新索引和长度。保存时可能增加约一个附件区的空间。写入前会在安装目录的 `Recovery` 生成校验记录，异常退出后请保留文件路径和恢复记录，用原安装位置重新打开视频。
- 支持单张命名为 `cover.jpg`、`cover.png` 或 `cover_land.jpg` 等的封面。替换后统一为 `cover.jpg`。「恢复自动」移除当前主封面。多个主封面、独立小封面、未知长度、部分加密或多段文件、异常索引和索引空间不足时会拒绝写入。附件区上限 64 MiB，单张封面上限 8 MiB。
- 资源管理器可使用 Icaros 显示内嵌封面。启用 `.mkv` 和内嵌封面读取后刷新文件夹。FrameCover 安装程序不修改默认播放器和缩略图提供程序。

## WMV 保存方式

- 对普通本地 WMV 使用 ASF 的 `WM/Picture`。文件头空间够用时直接写入，并记录原始文件头供中断恢复。每次需要扩容时都会先请求确认，取消不会修改视频。
- 扩容会在同目录临时写入完整文件，核对封面、媒体和索引后替换原文件，同时预留 256 KiB。需要额外磁盘空间，若进程在复制期间异常退出，可在确认原视频完好且应用已关闭后清理遗留的 `.framecover-*.part`。
- 加密、直播流、不明确的多张图片、结构异常和部分特殊索引暂不支持。部分 WMV 的寻址与倒退速度取决于解码器和关键帧间隔。
- 资源管理器可用 Icaros 显示内嵌封面，需启用 `.wmv` 和封面选项。安装器会添加右键菜单和快捷方式，保留你的默认播放器和缩略图设置。

## 分片 MP4 和 TS 转封装

1. 安装时按提示获取 [FFmpeg 和 FFprobe](THIRD-PARTY.md)。离线安装可将指定版本的两个程序放在安装脚本旁，或用 `-FFmpegDirectory` 指定所在目录。
2. 右键分片 MP4 选择「设置视频封面」，或右键 TS 选择「TS 视频转 MP4 并设置封面」。也可将视频拖入窗口。
3. 帧数选项左侧的 **覆盖原文件** 默认勾选。选帧后点击「转为 MP4」或按 Enter。源文件在导出校验通过后移入回收站。分片 MP4 沿用原文件名，TS 改用同名 MP4，遇到已有 MP4 时需另选名称。
4. 取消勾选后点击「另存 MP4」即可保留原件。分片 MP4 的新文件名带有「 (封面)」，重名时自动编号。导出期间可按 Esc 取消。

请预留一个完整 MP4 的磁盘空间。程序直接复制兼容的音视频流，嵌入所选 JPEG，并核对轨道、包数及封面。分片 MP4 还会比对每条音视频轨的压缩数据。普通 MP4 和 WMV 沿用原有保存方式。转封装可能改变时间基、容器标签及索引布局。

覆盖要求本地固定磁盘支持临时硬链接和回收站。回收不可用时程序会保留源文件和已验证的 MP4 并提示。回收站内的原件仍占空间。异常退出后请保留 `.framecover-*.original.*` 安全链接及原文件，确认文件完整前不要清理。未完成的输出可能使用 `.framecover-*.part.mp4` 文件名。

支持普通未加密的单节目 TS，含一条视频轨和零条或多条兼容音轨。独立字幕、数据轨、多节目、加密或不兼容的编码会阻止导出。时间基、起始时间和容器元数据可能变化。转换后的封面可按普通 MP4 的方式更换。

## 从源码构建

在 Windows x64 安装 .NET 10 SDK，进入源码根目录，用 PowerShell 运行下列命令。测试需要交互式 Windows 会话。将指定的 x64 解码库、FFmpeg 和 FFprobe 放在同一目录，或用 `-FFmpegDirectory` 指定后两个程序的目录。

```powershell
.\scripts\Build.ps1
.\scripts\Test.ps1 -LibMpv 'E:\Dependencies\libmpv-2.dll'
```

构建输出位于 `artifacts`。可以在解压后的安装包目录运行 `.\Setup.ps1 -Destination 'E:\Apps\FrameCover' -Portable` 自选位置并跳过外壳集成。图标已包含在源码内，可用 Windows PowerShell 运行 `scripts\Icon.ps1` 重新生成。

[许可证](LICENSE)为 GPL-3.0-or-later。Windows 包不附带解码库或 .NET 运行时。详见[第三方说明](THIRD-PARTY.md)和[发布检查清单](docs/RELEASE.md)。
