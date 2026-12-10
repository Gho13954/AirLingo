# 打包

在项目根目录执行，发布至 `../LocalServer/AirLingo`，不生成或修改压缩包：

```sh
python3 scripts/prepare_models.py
python3 scripts/prepare_runtime.py osx-arm64
python3 scripts/prepare_runtime.py win-x64
python3 scripts/prepare_windows_vcrt.py
python3 scripts/prepare_ocr.py
python3 scripts/prepare_speech.py osx-arm64
python3 scripts/prepare_speech.py win-x64
python3 scripts/sign_macos.py --initialize  # Mac 首次配置固定本地签名
python3 scripts/publish.py osx-arm64
python3 scripts/publish.py win-x64
```

Intel Mac 仅保留打包指令：`python3 scripts/publish.py osx-x64`，需先准备该架构的运行时和语音资源。

HY 后端及 `prepare_hunyuan.py` 保留，当前版本不打包 HY 模型或运行时。

Mac 签名位于 `~/Library/Application Support/AirLingoBuild/signing`，请备份并沿用；不进入源码或发布包，缺失时打包会停止。本地自签名不等于 Apple Developer ID 公证。
