FrameCover 1.9.4  |  Windows x64

安装 .NET 10 桌面运行时 x64，完整解压后双击 Install.cmd。优先安装到 D:\Programs\FrameCover，没有 D 盘时使用当前用户的本地程序目录。
若缺少指定的解码库，脚本会先询问是否允许下载官方 mpv.net 压缩包并校验。离线时可以把匹配的 libmpv-2.dll 放在 Install.cmd 旁。
自选安装目录可运行 .\Setup.ps1 -Destination 'E:\Apps\FrameCover'。加 -Portable 可跳过右键菜单与开始菜单注册。
分片 MP4 和 TS 转封装组件需另下载约 114 MiB。离线安装可在脚本旁放置 THIRD-PARTY.md 指定版本的 ffmpeg.exe 和 ffprobe.exe。
卸载时关闭程序，运行安装目录内的 Uninstall.cmd。个人设置保留。

程序按内容识别 MP4、MKV、WMV 和 MPEG-TS。扩展名错误或缺失时可拖入文件，或选择「所有文件（按内容识别）」。直接嵌入封面保留原文件名。
右键本地 MP4、MKV 或 WMV，选择「设置视频封面」。拖动时间轴，按左右键微调，然后点击「设为封面」或按 Enter。保存校验成功后窗口自动关闭。按 F1 查看快捷键。
「恢复自动」会移除内嵌封面，无法找回之前被替换的自定义图片。资源管理器是否显示封面取决于缩略图提供程序和缓存。
MP4 末尾的四行数字文本（每行五位 ASCII 数字和一个 LF，共 24 字节）会原样保留，保存后逐字节校验。
含 mdta 元数据的 MP4 优先快速保存。原元数据块与 JPEG 封面分开存放，保存后核对原始字节。部分布局需要无损转封装，可取消「覆盖原文件」保留原片。选帧后才发现索引空间不足时会询问是否另存。损坏的键表或冲突的二进制封面会阻止写入。
快速保存会直接修改原文件的元数据，可能移动片头索引，影响网页渐进播放。重要视频请先备份。中断后请保留 Recovery 目录并用同一安装位置重新打开原路径的视频。
普通 MKV 将选帧保存为内嵌附件 cover.jpg，保留 MKV 格式和其他附件。多张主封面、未知长度、加密、索引异常或空间不足时可能拒绝保存。可用 Icaros 显示封面，启用 .mkv 和内嵌封面。
WMV 支持固定包长的普通索引和简单索引共存。简单索引的文件 ID 为空时会检查包范围和顺序，并与已有普通索引的关键帧位置核对。非空 ID 冲突或未知索引仍会阻止写入。
WMV 空间不足时会先请求确认，再用同目录临时文件扩容并校验。显示封面可使用 Icaros，启用 .wmv 和内嵌封面。
TS 支持 MP2 音频无损复制。部分工具将封装后的音轨标为 MP3，保存前会逐轨核对压缩音频字节数和 SHA-256。播放器兼容性可能有差异，首次可取消覆盖。部分 H.264 参数顺序问题会在内存中处理。
分片 MP4 和 TS 会转封装为普通 MP4，直接复制兼容音视频流。帧数选择左侧「覆盖原文件」默认勾选，校验通过后将原件移入回收站。源文件扩展名为 .mp4 时，回收成功后沿用原文件名，其他扩展名改用 .mp4，遇到同名文件时另选文件名。取消勾选即可保留原件。回收不可用时保留两个文件。请预留一个视频大小的空间，按 Esc 可取消导出。多节目、加密、独立字幕或数据轨不支持。
本软件按 GPL-3.0-or-later 提供，不附带担保。详见 LICENSE 和 THIRD-PARTY.md。

Requires Windows x64 and .NET 10 Desktop Runtime. Extract the archive and run Install.cmd. Confirm the upstream downloads or provide the pinned decoder, ffmpeg.exe and ffprobe.exe. FrameCover detects MP4, MKV, WMV and MPEG-TS by content. Drag in a mislabeled file to open it. TS and fragmented MP4 export copies compatible streams into a regular MP4. By default the original goes to the Recycle Bin after verification. Clear 覆盖原文件 to keep both. Run Uninstall.cmd from the installed folder to remove it.
MKV stores cover.jpg as an attachment without re-encoding. Right-click an MP4, MKV or WMV and select 设置视频封面. Scrub, refine with arrow keys and press Enter to save and close. WMV header growth needs confirmation and temporary disk space. Back up important files first. Moving the movie index can affect web fast start. Keep Recovery after interruptions.
