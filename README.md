# AirLingo

离线翻译桌面应用，支持简体中文、繁体中文、英语和日语。

- 内置 OPUS-MT 与 HY-MT1.5-1.8B，默认 OPUS；在设置中选择模型并保存后生效，无需重启。
- 输入停顿后自动翻译，也可点击翻译按钮，结果实时显示。
- 文本页支持拖入 TXT、Markdown；语音页使用内置 SenseVoice-Small，麦克风按停顿分段识别，也可导入音视频并将文字转到翻译。
- 点击“导入”右侧的截图按钮框选识字，或按 **Command + F3（Mac）/ Ctrl + F3（Windows）**；快捷键可在参数设置里修改并保存。
- 默认保留最近 10 次记录，可调整、查询和批量删除；不使用数据库。
- 只加载当前翻译模型，空闲 30 秒释放；OCR 和语音任务结束后释放各自模型。

Windows 打开 `AirLingo.exe`；M 系列 Mac（macOS 14+）打开 `AirLingo.app`。首次录音需允许麦克风；Mac 首次截图需允许屏幕录制，功能键模式可能需要同时按 Fn。

开发：.NET 10、Avalonia 12.1.1。`dotnet build AirLingo.slnx`。

发布包输出至 `../LocalServer/AirLingo`：

```sh
python3 scripts/prepare_ocr.py  # 开发打包时准备识字资源
python3 scripts/prepare_speech.py win-x64
python3 scripts/prepare_speech.py osx-arm64
python3 scripts/sign_macos.py --initialize  # Mac 首次配置固定本地签名
python3 scripts/publish.py win-x64
python3 scripts/publish.py osx-arm64
# Intel Mac 仅保留打包指令：python3 scripts/publish.py osx-x64
```

打包前需先通过 `prepare_models.py`、`prepare_runtime.py <rid>`、`prepare_hunyuan.py` 准备双模型及对应运行时；Windows 还需 `prepare_windows_vcrt.py`。最终用户无需下载模型。

Mac 本地签名固定保存在 `~/Library/Application Support/AirLingoBuild/signing`，请备份并沿用；不进入源码或发布包，缺失时打包会停止。由旧临时签名迁移需重新授权一次；本地自签名不等于 Apple Developer ID 公证。
