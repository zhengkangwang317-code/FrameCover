# 参与开发

应用入口和交互位于 `src/Main.xaml.cs`，界面在 `src/Main.xaml`。解码、截图、步进和 JPEG 编码在 `src/Decoder.cs`，MP4 结构解析和写入恢复在 `src/Mp4.cs`。

使用 Windows x64 和 .NET 10 SDK。按 [README](README.md) 构建，并运行 [回归测试](docs/TESTS.md)。界面变更请检查深浅主题、最小窗口和高 DPI。涉及 MP4 写入时，请覆盖成功、拒绝、回滚和重启恢复，并验证媒体数据没有变化。

测试请使用自制的无隐私样本。不要提交真实视频、路径、解码库、恢复记录或 `artifacts`。提交前请确认你有权按 GPL-3.0-or-later 许可贡献的内容。
