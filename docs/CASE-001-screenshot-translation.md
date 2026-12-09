# CASE-001：截图识字翻译

状态：待实现，仅记录需求与可行性方案；不修改当前界面、不启用快捷键、不加入当前发布包。
记录日期：2026-12-08。范围：Windows x64、M 系列 Mac。

## 已确认需求

- 翻译页在“导入”右侧增加截图图标，悬停显示“截图”。
- 支持全局快捷键截图，默认 **F3**；应用运行且不在前台时也能触发。
- 参数设置中可修改快捷键，遵循现有规则：点击“保存”后生效，重新进入设置恢复已保存值。
- 截图识别文字后用于翻译，保持离线、内置资源及低后台占用。

## 建议交互

1. 点击截图按钮或按已保存的快捷键，进入区域框选；截图时避免把 AirLingo 和选区遮罩自身截进去。
2. 选择区域后离线识字，按阅读顺序保留文字和段落。
3. 成功后显示翻译页，将识别结果填入原文，原语言设为自动识别，保留用户选定的翻译语言。
4. 复用现有输入防抖与流式翻译，只发起一次翻译；原文仍可编辑修正。
5. Esc／右键取消截图，橙色吐司“取消截图”；无文字时橙色吐司“未识别到文字”。这两种情况保留原有内容。
6. 识别完成用蓝色吐司“已识别文字”，失败用错误提示；后续自动翻译完成不再弹吐司。

识别成功才替换输入并取消旧翻译。识别期间如果用户已修改输入或点击 Logo 刷新，旧 OCR 结果不得回填。记录沿用现有文本记录规则，不保存截图图片。

## 可行性与选型建议

结论：可行，但需要平台截图适配和额外 OCR 能力，两个翻译模型仍只负责文本翻译。

| 能力 | 建议方案 | 待验证点 |
| --- | --- | --- |
| 区域截图 | Avalonia 框选界面配合 Windows／macOS 原生截图接口 | 多显示器、缩放、Retina、负坐标、受保护窗口及取消恢复 |
| 离线 OCR | 优先评估 PP-OCRv5 Mobile 检测与识别模型，使用 ONNX Runtime CPU 推理 | C# 预处理／解码、转换后精度、win-x64 与 osx-arm64 原生依赖 |
| 全局快捷键 | 平台注册服务；Windows 使用 RegisterHotKey，macOS 原生注册方式先做小型验证 | F3／Fn 行为、系统保留键、占用冲突、后台触发 |
| 业务串联 | 识字结果进入现有输入更新与翻译调度 | 避免重复翻译、旧结果覆盖、重复保存记录 |

PP-OCRv5 的混合识别模型覆盖简中、繁中、英语、日语，RapidOCR 提供相应 ONNX 路线，可作为模型与处理流程参考。正式引入前锁定模型版本、校验值及对应授权，不使用运行时自动下载。[PaddleOCR 文档](https://www.paddleocr.ai/v3.3.1/en/version3.x/module_usage/text_recognition.html)、[RapidOCR 模型清单](https://rapidai.github.io/RapidOCRDocs/main/en/model_list/)、[ONNX Runtime C#](https://onnxruntime.ai/docs/get-started/with-csharp.html)。

Windows.Media.Ocr 官方支持要求桌面应用具有包身份；新版 Snipping Tool 返回文件的流程也涉及包身份。因此当前免安装目录包不以这两条路径作为唯一实现。[Windows OCR](https://learn.microsoft.com/en-us/uwp/api/windows.media.ocr?view=winrt-26100)、[Snipping Tool 集成](https://learn.microsoft.com/en-us/windows/apps/develop/launch/launch-snipping-tool)。

macOS 系统 Vision 可作为后续减小额外资源的备选，但需要按系统版本确认四种语言支持。截图需要系统屏幕录制授权；当前发布包最低 macOS 12，必须核对 ScreenCaptureKit 及单帧接口的版本要求，准备兼容路径后再确定实现。[Apple Vision](https://developer.apple.com/documentation/vision/vnrecognizetextrequest)、[ScreenCaptureKit](https://developer.apple.com/documentation/screencapturekit)。

## F3 与设置保存

- 默认值保持 F3。Mac 默认键盘行为下，可能需要按 **Fn + F3** 才发送标准 F3；不擅自修改系统键盘设置。允许用户在参数设置里换键。[Apple 功能键说明](https://support.apple.com/en-us/102439)。
- 设置页录入快捷键时暂停该字段捕获到的截图触发，避免录入过程启动截图。
- 保存时验证并注册新快捷键。失败则提示冲突，保留旧绑定和已保存设置；成功后注销旧绑定。
- 无变化不重复注册；保存文件失败须回滚注册；应用退出时注销。按住快捷键不连续创建截图任务。[RegisterHotKey](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-registerhotkey)。
- 快捷键在应用进程存活期间有效。当前应用关闭主窗口会退出；如果以后要求点击关闭仍可截图，另行规划托盘／后台驻留行为。

## 占用控制与接入位置

- 空闲时不加载 OCR 模型；仅保留快捷键注册，不循环截屏、不监控剪贴板。
- 优先独立短生命周期 OCR 工作进程，一次只识别一个区域，完成、取消或超时后退出；识别结束再进入翻译阶段。已有翻译模型仍按当前规则管理，不承诺两类模型任何时刻都不会短暂重叠。
- 限制图像像素量、识别文本长度、线程数和任务数；释放截图、原生图像对象、ONNX 会话及 IPC 缓冲。尽量内存传输，如需临时文件则在所有退出路径清理。
- 额外包体、识字峰值内存和首次延迟目前未实测，不将模型文件大小当作运行内存。先完成原型测量，再决定是否引入。
- 依照现有分层：Model 增加快捷键配置及识别结果；Interface 声明截图、OCR、全局快捷键契约；Service 实现平台服务与识字；Desktop 处理框选、按钮和设置。复用现有反馈、取消、防抖、历史记录与原子配置存储。

### 占用预算（2026-12-09，未进行 OCR 推理实测）

- 已通过 HTTP 文件长度核对 RapidOCR v3.10.0 的 PP-OCRv5 Mobile ONNX：检测 4,819,576 字节、识别 16,631,306 字节、可选方向分类 1,018,508 字节，三者合计约 21.43 MiB。[候选模型清单](https://raw.githubusercontent.com/RapidAI/RapidOCR/main/python/rapidocr/default_models.yaml)。
- 已检查 ONNX Runtime 1.32.0 NuGet 包目录：Windows x64 核心 DLL 约 19.65 MiB，Mac arm64 核心 dylib 约 45.42 MiB。完整开发包包含多架构及开发库，不应整个塞进发布包。[运行库包](https://www.nuget.org/packages/Microsoft.ML.OnnxRuntime/1.32.0)。
- 采用 C# CPU 工作进程、复用现有 .NET／图像处理依赖、仅打包目标架构时，硬盘增量暂估 **60～100 MB**。引入额外图像运行库、另带一份运行环境或更换模型会改变此估算。
- 普通局部截图识别期间，额外内存先按 **150～400 MB** 作工程预算，包含工作进程、模型、图像和中间张量；这是预估范围，不是上限或测量结果。整屏高分辨率／多屏截图可能更高，需限制处理像素并验证峰值。
- 空闲时 OCR 工作进程不运行，OCR 模型不常驻；主界面仅保留快捷键及少量状态。应实测识别完成后的回落，不能保证应用总 RSS 精确恢复到同一个数字。

## 后续验证顺序

1. 双平台最小原型：F3 注册、截图权限、框选区域和四种语言 OCR，先确认免安装包能运行。
2. 接入按钮、设置“保存后生效”、原文回填和现有翻译队列。
3. 验证后台触发、Fn／快捷键冲突、取消／无文字、权限拒绝、多屏混合缩放及截图后编辑输入。
4. 连续截图 100 次和长时间闲置，记录进程数、RSS／原生内存、句柄及临时文件，确认回落稳定而非持续增长。
5. 完全断网验证内置资源，再更新 Windows／M 系列 Mac 发布包。
