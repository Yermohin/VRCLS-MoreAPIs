# VRCLS-MoreAPIs

基于 [VoiceLinkVR/VRCLS](https://github.com/VoiceLinkVR/VRCLS) 的非官方 API 增强版。你可以用一家服务商识别语音，再用另一家翻译。识别、翻译与语音合成可以分别填写 API Key、模型名称和接口地址。

## 配置语音识别

在「设置 → 语音识别」中按服务商文档选择接口格式。模型名称不会自动切换接口格式。

| 接口格式 | 填写的地址 | 适用服务 |
| --- | --- | --- |
| 普通识别 · Audio Transcriptions | `https://<主机>/v1` 或完整的 `/audio/transcriptions` 地址 | 接收 multipart WAV 并返回 JSON 文本字段 `text` 的[兼容服务](https://developers.openai.com/api/docs/guides/speech-to-text) |
| 普通识别 · Chat Completions 音频输入 | HTTPS API 根地址或完整的 `/chat/completions` 地址 | 接收 `input_audio` 中的 Base64 WAV，按提示词转写并返回文本的多模态模型 |
| 普通识别 · DashScope ASR | 如 `https://dashscope.aliyuncs.com/compatible-mode/v1` | 使用音频 Data URI 和 `asr_options` 的接口 |
| 实时识别 · DashScope Realtime | 如 `wss://dashscope.aliyuncs.com/api-ws/v1/realtime` | 兼容该协议的 16 kHz PCM 流式接口，其他 WebSocket 协议需要单独适配 |

普通识别通过本机语音活动检测分句，需要 `pre-models/silero_vad.onnx`。实际转写由所选服务完成。实时识别在监听期间持续发送音频。请仅使用可信服务，并在录制或上传他人语音前获得同意。

### Qwen Audio 4 说话人编号

选择「普通识别 · DashScope ASR」并填写 `qwen-audio-4-asr`。在语音识别的 Extra Body 中填入 `{"diarization_enabled": true}` 开启说话人区分。使用上表的百炼地址时，程序会向同一主机的原生转写接口发送请求，把这些字段放入 `parameters`。留空时不发送额外参数。主窗口在译文前显示 `A：`、`B：` 等说话人标记，复制和朗读时不包含标记。每个通道连续 2 分钟没有有效语音后，下一次对话从 A 重新编号。

识别和翻译的 Extra Body 分开保存。识别选项对使用同一识别 API 的麦克风和监听都生效。其他普通 JSON 接口将选项合并到请求体顶层，Audio Transcriptions 接口将选项作为表单字段，实时接口将选项合并到会话配置。切换模型时请清除不兼容的参数。

新版 Windows 发行包已包含跨片段匹配模型。自行编译时请将 [ONNX 文件](https://github.com/k2-fsa/sherpa-onnx/releases/download/speaker-recongition-models/wespeaker_en_voxceleb_resnet34_LM.onnx) 放在 `pre-models/wespeaker_en_voxceleb_resnet34_LM.onnx`。该文件由 sherpa-onnx 分发，本项目未修改，原模型为 WeSpeaker 团队的 [WeSpeaker VoxCeleb ResNet34-LM](https://huggingface.co/Wespeaker/wespeaker-voxceleb-resnet34-LM)，采用 [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) 许可。

声音特征只保存在本次识别会话的内存中，麦克风和监听分别编号。短句可以匹配已有字母，但不足 0.7 秒的独立语音不会单独建立新编号。模型缺失、语音过短或匹配不确定时可能显示 `?：`。编号只用于辅助阅读，不能用于确认身份。

## 配置翻译和监听

使用支持的 Windows 输入法时，候选词会在主窗口内显示，选词按键仍由输入法处理。

输入区不再弹出悬停说明和右键菜单。可用 Ctrl+C、Ctrl+V、Ctrl+X、Ctrl+A 复制、粘贴、剪切和全选，也可点输入框左侧的粘贴按钮。

打开输入框上方的 TTS 选单，可分别为「麦克风与手动输入」和「监听音频」勾选原文及三路译文。勾选任意一项开启播报，全部取消则关闭。两组都有选择时，摘要用竖线分隔，左边是自己，右边是对方。例如 `原文 | 译文1` 表示播报自己的原文和对方的第一路译文。只选一组时仅显示所选内容。

主窗口输入框上方的「输入麦克风」选择录音设备，「对方说的语言」指定监听时识别的原文语言，「我的发言译为」设置麦克风和打字共用的第一翻译目标。要修改对方发言的翻译目标，请在设置中调整监听音频的翻译目标。

1. 在「设置 → 翻译」中分别选择麦克风和监听音频的源语言及翻译目标。中文模型选「使用语音识别API配置」。选「自动识别」时由模型判断语言。实际语种支持取决于模型。
2. 翻译服务选 OpenAI，填写翻译专用密钥、模型名和兼容 Chat Completions 的地址。可用 Extra Body 添加服务商参数。翻译模型也保留了对 `qwen-mt-*` 的适配。
3. 如需只监听 VRChat，选择应用音频并指定 VRChat 进程。修改识别配置后重新开启监听。普通识别遇到单次 HTTP 400 或网络超时会跳过当前片段，连续 3 段失败后暂停。部分服务端错误会延迟 1 秒重试一次。鉴权或权限错误会立即暂停对应通道。

此分支使用独立配置目录 `%APPDATA%\VRCLS-MoreAPIs`，首次启动需重新填写密钥。识别、OpenAI 兼容翻译和自定义语音合成密钥使用当前 Windows 用户的 DPAPI 加密保存。请勿公开配置文件或日志。

## 配置语音合成（TTS）

1. 在「设置 → TTS」顶部填写百炼密钥、模型名称和 HTTPS 地址。北京地域示例为 `qwen-audio-3.1-tts-flash` 和 `https://dashscope.aliyuncs.com/api/v1`。自定义地址需要支持[百炼 Qwen Audio 合成协议](https://help.aliyun.com/zh/model-studio/qwen-audio-tts-http-api)。
2. 在「引擎与音色」选择「自定义 API（使用上方配置）」。默认音色是日语男声 Nagi，也可填写同地域、同模型的已授权音色 ID。仅填写 API 配置不会切换引擎。
3. 选择播报输出设备，先试听再启用 TTS。麦克风和打字共用麦克风播报路线。若只想听自己的第一条译文，仅勾选麦克风路线的「译文1」，取消游戏监听路线的所有播报项。
4. 程序按所选原文或译文的语言提示模型，接收完整音频后播放。「自然会话」适用于所有语言，指令可编辑或关闭，便于对比同一句话的语调。

启用自定义 API 后，所选文本和音色 ID 会发送至配置的服务，可能产生费用。请只使用可信地址。

## 开发与测试

在 Windows 上安装 .NET 8 SDK，在仓库根目录执行以下命令。模拟测试不需要真实密钥，也不会调用云服务。

```powershell
git -c submodule.ref/openvr.url=https://github.com/ValveSoftware/openvr.git submodule update --init ref/openvr
dotnet build 03.VRCLS.UI/03.VRCLS.UI.csproj -c Release
dotnet run --project tests/MoreApisSmoke -c Release
```

以下保留上游项目说明。

---

# VRCLS - VRChat LinguaSync

VRCLS 全称 **VRChat LinguaSync**。这是面向 VRChat 的实时语音识别、翻译、语音合成、OSC 与 SteamVR 同步工具，也是原 Python 版 VRCLS 的 C#/.NET 8 + WPF 重制版。

VRCLS 不只是字幕浮窗。它可以把麦克风、监听音频、手动输入和 VRChat 照片转成可同步的多语言内容，并通过主窗口、VRChat Chatbox、SteamVR 掌心面板或 TTS 播报输出。

## 当前能力

### 识别与音频采集

- 麦克风识别：支持常开、按键切换和按住说话。
- 监听音频识别：支持系统 loopback 音频，以及 Windows 10 2004+ 上的指定应用音频捕获，默认目标应用为 VRChat。
- 双路输入管理：麦克风和监听音频可分别设置设备、自动启动、热键和触发模式。
- 实时音量反馈：主窗口显示麦克风和监听音频电平。
- VAD 语音活动检测：基于 Silero VAD，支持麦克风和监听音频独立阈值、最短静音分段、最大片段时长。
- VAD 校准：内置麦克风和监听音频校准窗口，便于快速找到合适阈值。
- 本地识别：支持 Sherpa-ONNX 本地流式识别，仅用于麦克风链路。
- 服务端识别：支持后端 ASR，并可为中文识别选择 FireRed/SenseVoice 等引擎。

### 翻译

- 多通道语言设置：麦克风、监听音频、手动输入、拍照翻译可以分别配置语言。
- 最多三路目标语言：识别结果可以同时输出译文 1、译文 2、译文 3。
- 多翻译引擎：支持开发者服务器、OpenAI 兼容接口，以及 Google、Bing、Baidu、Yandex、DeepL、LibreTranslate 等非开发者引擎。
- OpenAI 兼容参数：支持 API Key、Base URL、模型名、temperature、max tokens、extra body、system prompt 和预设模板。
- 翻译运行时热更新：可从更新中心同步最新翻译配置和翻译运行时能力。
- 显示过滤：可控制主窗口显示原文/译文通道，并支持过滤 Emoji。

### VRChat 与 SteamVR 输出

- VRChat OSC Chatbox：支持目标 IP/端口、Chatbox 模板、发送提示音和退出行为配置。
- OSC 接收：可监听 VRChat 状态，并通过混合模板拼接本地文本和 OSC 状态。
- SteamVR 掌心字幕：支持右手/左手、手柄/手势追踪、掌心/手背/头部悬浮锚点。
- SteamVR 面板调节：支持尺寸、字体缩放、非文字透明度、位置偏移、旋转偏移和光标轴反转。
- SteamVR 自动启动：可注册到 SteamVR，并使用 SteamVR 自动拉起机制。
- VR 内操作：SteamVR 面板可触发麦克风/监听开关、拍照翻译、锚点切换、复制字幕等动作。

### TTS 语音合成

- 服务器 TTS 与本地系统 TTS 两种模式。
- 服务端音色提供方：支持 Edge-TTS、Qwen-TTS、MOSS-TTS、OmniVoice。
- Qwen 语气控制：支持自动语气和自然语言语气指令。
- 内置音色与声音克隆：Qwen/MOSS/OmniVoice 支持内置音色或声音克隆模式。
- 声音预设管理：支持声音克隆预设、预设市场、导入/导出预设包和自定义参考音频。
- 播报控制：可选择输出设备、语速、音量、打断策略，并分别决定麦克风/监听音频播报原文或各路译文。
- 音色试听：支持当前音色、输出设备和语速组合的试听。

### 拍照翻译

- 可等待下一张 VRChat 照片并自动触发拍照翻译。
- 支持文字结果和图片结果两种返回模式。
- 拍照翻译使用独立目标语言，默认翻译为中文。
- 主窗口和 SteamVR 面板均可显示拍照翻译状态与结果。

### 用户中心、更新与工具

- 官网浏览器授权登录：客户端不接收或保存官网密码。
- 匿名试用模式和自建旧版服务器兼容模式。
- 用户中心：展示用户资料、连接状态、账户额度、到期时间、区间用量明细。
- 爱发电流程：支持发电引导、方案读取、支付后自动激活校验。
- 更新中心：支持应用更新、模型包安装、翻译配置热更新。
- 多语言界面：支持中文、English、日本語、Français、Русский。
- 外观与辅助：支持主窗口尺寸、背景透明度、点击字幕复制字段、运行日志查看和打开日志文件。
- 实验性关键词动作：可通过识别文本中的关键词触发自定义动作脚本和 Avatar 参数操作。

## 项目结构

```text
VRCLS-CSharp
├── 01.VRCLS.Core
│   ├── Models/          # 配置、状态、事件数据、枚举和传输模型
│   ├── Interfaces/      # 音频、识别、翻译、TTS、OSC、SteamVR、更新等接口
│   ├── Events/          # 音频管道事件
│   └── Helpers/         # 配置存储、版本、平台能力等工具
├── 02.VRCLS.Services
│   ├── Audio/           # 音频捕获、VAD、Opus、音频管道
│   ├── Recognition/     # 本地 Sherpa 与服务端识别
│   ├── Translation/     # OpenAI、服务端与嵌入式翻译运行时
│   ├── Tts/             # 服务端 TTS 与本地系统 TTS
│   ├── VR/              # SteamVR/OpenVR 掌心面板
│   ├── External/        # OSC
│   ├── Update/          # 应用、模型、翻译配置更新
│   └── Photo/           # VRChat 拍照翻译
├── 03.VRCLS.UI
│   ├── Views/           # 主窗口、设置页、弹窗和工具窗口
│   ├── ViewModels/      # WPF/MVVM 状态与命令
│   ├── Services/        # UI 侧目录、日志、音色预设、VAD 校准等服务
│   ├── Resources/       # 多语言资源
│   └── Assets/          # 图标与应用资源
├── scripts/             # 发布、安装包、翻译运行时和资源桶脚本
├── docs/                # 设计、迁移、更新、拍照翻译等说明
└── tests/               # 控制台和后端烟测项目
```

## 技术栈

| 模块 | 技术 |
| --- | --- |
| 桌面 UI | WPF, MaterialDesignThemes, .NET 8 |
| 架构 | MVVM, Microsoft.Extensions.DependencyInjection |
| 音频 | NAudio, WASAPI loopback, Windows application audio capture |
| VAD | Silero VAD, Microsoft.ML.OnnxRuntime |
| 本地 ASR | Sherpa-ONNX |
| 翻译 | OpenAI compatible API, Python translators runtime, server API |
| TTS | Server TTS, System.Speech/本地系统语音, NAudio playback |
| VRChat OSC | VRCOscLib |
| SteamVR | OpenVR |
| 配置 | System.Text.Json, `%APPDATA%\VRCLS\config.json` |
| 日志 | Serilog |
| 更新 | NetSparkle, 自定义模型/翻译配置更新服务 |

## 环境要求

- Windows 10/11。
- .NET 8 SDK，用于源码编译和运行。
- 麦克风设备。
- 使用指定应用音频捕获时，需要 Windows 10 2004+ 或更新系统。
- 使用 VRChat Chatbox 发送时，需要在 VRChat 中启用 OSC。
- 使用 VR 内字幕面板时，需要 SteamVR/OpenVR 环境。

## 构建与运行

```powershell
dotnet restore .\VRCLS.sln
dotnet build .\VRCLS.sln
dotnet run --project .\03.VRCLS.UI\03.VRCLS.UI.csproj
```

如果只需要验证服务链路，也可以运行测试项目：

```powershell
dotnet run --project .\tests\VRCLS.ConsoleTest\VRCLS.ConsoleTest.csproj
dotnet run --project .\tests\VRCLS.BackendSmoke\VRCLS.BackendSmoke.csproj
```

## 模型与资源

应用启动和更新中心会检查所需模型包。常见资源包括：

- Silero VAD ONNX 模型，用于语音活动检测。
- Sherpa-ONNX 本地识别模型，用于麦克风本地流式识别。
- 翻译运行时和能力文件，用于非开发者翻译引擎。
- TTS 音色目录和声音克隆预设包。

本地 Sherpa 识别目前只用于麦克风；监听音频识别走服务端链路。

## 配置位置

默认配置文件保存在：

```text
%APPDATA%\VRCLS\config.json
```

配置仍保持对旧版字段的兼容，新增设置会尽量映射到现有 JSON 结构，避免破坏用户已有配置。

## 发布脚本

常用脚本位于 `scripts/`：

- `publish.ps1`：发布普通构建。
- `publish_with_premodels.ps1`：发布带预置模型的构建。
- `build-installer.ps1`：生成 Inno Setup 安装包和 NetSparkle appcast。
- `build-update-manifest.ps1`：生成更新清单。
- `generate_bucket_layout_gui.py`：生成/上传静态资源桶布局的 GUI 工具。

## 文档

更多设计和实现细节见 `docs/`，包括：

- [项目结构梳理](docs/项目结构梳理.md)
- [迁移方案](docs/迁移方案.md)
- [开发说明](docs/开发说明.md)
- [更新功能规格](docs/UPDATE_FEATURE_SPEC.md)
- [VRChat 拍照翻译实现说明](docs/2026-04-12_VRChat拍照翻译实现说明.md)
- [声音克隆音色预设](docs/声音克隆音色预设.md)

## 增强版贡献者

- [Yermokhin](https://github.com/Yermohin) — 开发与维护
- [Ori (OpenAI Codex)](https://github.com/codex) — AI 辅助编程

## 许可证

本项目基于原 VRCLS 项目的许可证，具体条款待确认。

## 联系方式

项目维护者：boyqiu001

原项目地址：https://github.com/VoiceLinkVR/VRCLS
