FrameCover 1.5.0  |  Windows x64

安装 .NET 10 桌面运行时 x64，完整解压后双击 Install.cmd。优先安装到 D:\Programs\FrameCover，没有 D 盘时使用当前用户的本地程序目录。
若缺少指定的解码库，脚本会先询问是否允许下载官方 mpv.net 压缩包并校验。离线时可以把匹配的 libmpv-2.dll 放在 Install.cmd 旁。
自选安装目录可运行 .\Setup.ps1 -Destination 'E:\Apps\FrameCover'。加 -Portable 可跳过右键菜单与开始菜单注册。
TS 转封装组件需另下载约 114 MiB。离线安装可在脚本旁放置 THIRD-PARTY.md 指定版本的 ffmpeg.exe 和 ffprobe.exe。
卸载时关闭程序，运行安装目录内的 Uninstall.cmd。个人设置保留。

右键本地 MP4 或 WMV，选择「设置视频封面」。拖动时间轴，按左右键微调，然后点击「设为封面」或按 Enter。保存校验成功后窗口自动关闭。按 F1 查看快捷键。
「恢复自动」会移除内嵌封面，无法找回之前被替换的自定义图片。资源管理器是否显示封面取决于缩略图提供程序和缓存。
快速保存会直接修改原文件的元数据，可能移动片头索引，影响网页渐进播放。重要视频请先备份。中断后请保留 Recovery 目录并用同一安装位置重新打开原路径的视频。
WMV 空间不足时会先请求确认，再用同目录临时文件扩容并校验。显示封面可使用 Icaros，启用 .wmv 和内嵌封面。
右键 TS 视频选择「TS 视频转 MP4 并设置封面」。选帧后「另存 MP4」，只复制兼容的音视频流，保留原 TS。同名时另选文件名，按 Esc 可取消导出。多节目、加密、独立字幕或数据轨不支持。
本软件按 GPL-3.0-or-later 提供，不附带担保。详见 LICENSE 和 THIRD-PARTY.md。

Requires Windows x64 and .NET 10 Desktop Runtime. Extract the archive and run Install.cmd. Confirm the upstream downloads or provide the pinned decoder, ffmpeg.exe and ffprobe.exe. TS export creates a separate MP4 with the selected cover and preserves the original. Run Uninstall.cmd from the installed folder to remove it.
Right-click an MP4 or WMV and select 设置视频封面. Scrub, refine with arrow keys and press Enter to save and close. WMV header growth needs confirmation and temporary disk space. Back up important files first. Moving the movie index can affect web fast start. Keep Recovery after interruptions.
