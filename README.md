# AirLingo

离线翻译桌面应用，支持简体中文、繁体中文、英语和日语。

- 内置 OPUS-MT 与 HY-MT1.5-1.8B，默认 OPUS；在设置中选择模型并保存后生效，无需重启。
- 输入停顿后自动翻译，也可点击翻译按钮，结果实时显示。
- 默认保留最近 10 次记录，可调整、查询和批量删除；不使用数据库。
- 只加载当前模型，空闲 30 秒释放推理进程。

Windows 打开 `AirLingo.exe`；macOS 打开 `AirLingo.app`，选择对应芯片版本。

开发：.NET 10、Avalonia 12.1.1。`dotnet build AirLingo.slnx`。