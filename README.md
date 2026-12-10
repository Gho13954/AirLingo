# AirLingo

离线翻译桌面应用，支持简体中文、繁体中文、英语和日语。

- 内置 OPUS-MT 与 HY-MT1.5-1.8B，默认 OPUS；在设置中选择模型并保存后生效，无需重启。
- 输入停顿后自动翻译，也可点击翻译按钮，结果实时显示。
- 支持截图识字、文本文件拖入和离线语音转文字，可导入音视频文件。
- 默认保留最近 10 次记录，可调整、查询和批量删除；不使用数据库。
- 菜单栏 / 托盘常驻，Esc 隐藏窗口，Command + L（Windows：Ctrl + L）显示窗口；按键可修改或清空停用。
- 只加载当前翻译模型，空闲 30 秒释放推理进程；截图和语音识别结束后释放各自模型。

Windows 打开 `AirLingo.exe`；M 系列 Mac（macOS 14+）打开 `AirLingo.app`。

开发：.NET 10、Avalonia 12.1.1。`dotnet build AirLingo.slnx`。
