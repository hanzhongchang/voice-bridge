# Voice Bridge — 把 DSH 的本地语音输入变成全局能力

把 DeepSeek Harness 语音输入插件里的本地 SenseVoice 识别能力抽出来，做成一个常驻的本地服务 +
全局热键宿主：**在任意应用里按住右 Alt 说话，松开后文字直接输入到当前光标处**；
同时通过 HTTP / CLI 暴露给脚本、其他应用或其他 Agent 使用。

---

## 一、原插件是怎么工作的

DSH 的语音输入由 `@deepseek-ai/dsh-experimental-voice-input-bundle` 组合五个插件：

| 条目 | 作用 |
| --- | --- |
| `dsh-experimental-speech-to-text` | 识别器注册表（`speechToText` 服务）：注册、选择、`transcribe()` |
| `dsh-experimental-speech-to-text-sensevoice` | 本地 SenseVoice Provider（ONNX / CPU） |
| `dsh-speech-to-text-deepseek` | DeepSeek 云端识别 Provider |
| `dsh-experimental-api-speech-to-text` | 带鉴权的 Remote：`catalog / follow / prepare / configure / transcribe` |
| `dsh-experimental-client-ui-voice-input` | 浏览器麦克风按钮：录音、波形、语言/模型选择 |

一次输入的真实链路：

```
浏览器麦克风 (getUserMedia → MediaRecorder)
  → decodeAudioData + OfflineAudioContext 重采样为 16 kHz 单声道
  → encodeWave：PCM16 WAV (16 kB/s)
  → base64 → Remote speech.transcribe
  → SpeechToText.resolve() 选 provider（本机配置为 sensevoice-local）
  → SenseVoiceWorker.transcribe()
       ├─ 子进程 worker.js（约 33 KB，独立 Node 进程）
       ├─ sherpa-onnx-node (N-API) + onnxruntime.dll
       ├─ Silero VAD 切片（threshold 0.5 / 静音 0.5 s / 最短 0.25 s / 最长 30 s）
       ├─ SenseVoiceSmall int8 ONNX（228 MB）
       ├─ 首段起点回补 0.3 s（VAD 冷启动会晚报起点）
       └─ 私有回环 HTTP：POST /transcribe，Bearer token（32 字节随机数）
  → { text, audioSeconds, inferenceSeconds }
  → UI 插入到聊天输入框（不经过模型请求）
```

关键事实：

- 模型缓存在 `%USERPROFILE%\.dsh\speech-to-text\sensevoice\models\`
  - `sensevoice-onnx\model.int8.onnx`（228 MB）+ `tokens.txt`
  - `silero\silero_vad.onnx`（1.7 MB）
- 本机实测：模型加载约 2.1–2.3 s，5.8 s 中文语音推理约 0.45 s（CPU，2 线程）。
- 识别语言：`auto / zh / en / ja / ko / yue`，默认 `auto`；DSH 配置里 `defaultProvider: sensevoice-local`。
- 原插件把识别器关在子进程里，Host 通过回环 HTTP + 随机 token 调用，进程空闲 5 分钟自动回收。

**结论**：本地识别这一层与 DSH 的 UI、会话、Remote 协议完全解耦，真正需要的只有
「16 kHz PCM16 WAV → SenseVoice + VAD → 文本」。所以可以原样复用模型和 sherpa 运行时，
在 DSH 之外提供同样的能力。

---

## 二、现在的结构

```
voice-bridge\
├─ server\                本地转写服务（Node，无第三方依赖，复用 DSH 的 sherpa 运行时）
│  ├─ inference.cjs         WAV 解码 / 重采样 / Silero VAD / SenseVoice 推理
│  └─ server.cjs            HTTP：/health、/transcribe、/v1/audio/transcriptions
├─ cli\dictate.cjs         命令行：WAV → 文本（便于管道、脚本、其他 Agent 调用）
├─ windows\
│  ├─ DictateApp.exe       全局热键宿主：托盘、右 Alt 按住说话、录音、悬浮提示、注入文本
│  ├─ native\DictateApp.cs 上面程序的 C# 源码（.NET Framework 4.8，csc 编译）
│  ├─ start.ps1 / stop.ps1 / status.ps1
│  └─ install-autostart.ps1 / uninstall-autostart.ps1
├─ node_modules\           sherpa-onnx-node + sherpa-onnx-win-x64（从 DSH 安装包复制）
├─ samples\sample-zh.wav   示例语音（“你好，这是本地语音识别的测试。今天天气不错。”）
├─ config.json             端口、模型路径、热键、注入方式
└─ VoiceBridge.vbs         无窗口启动器（双击即用，也用于开机自启）
```

识别服务只监听 `127.0.0.1`，不对外网开放。

---

## 三、开始使用

1. 双击 **`VoiceBridge.vbs`**（或运行 `windows\start.ps1`）。托盘出现蓝色麦克风图标，提示“已就绪”。
2. 在任意输入框里**按住右 Alt**，看到底部悬浮条和音量条后说话，**松开**。
3. 松开约 1–2 秒后，识别结果自动粘贴到光标处（原剪贴板内容会恢复）。

托盘右键：暂停/恢复热键、打开配置、打开日志、使用说明、退出。双击托盘也可暂停/恢复。

想改按哪个键：编辑 `config.json` 的 `hotkey.pttKey`，支持
`RightAlt`（默认）、`LeftAlt`、`Alt`、`RightCtrl`、`CapsLock`、`F8`、`F9`、`F10` 或 `"0x"` 开头的虚拟键码。

> 右 Alt 被热键占用期间，AltGr 组合键（部分键盘布局）不可用；改 `pttKey` 即可避开。
> 对**以管理员身份运行的窗口**，普通权限程序无法注入按键：请同样以管理员启动本程序，或改用该窗口的粘贴。

---

## 四、作为通用能力调用

### HTTP

```powershell
# 原始 WAV（任意采样率/声道，服务内部重采样到 16 kHz）
curl.exe -X POST "http://127.0.0.1:17391/transcribe?language=auto" ^
  -H "Content-Type: audio/wav" --data-binary "@recording.wav"

# 纯文本返回
curl.exe -X POST "http://127.0.0.1:17391/transcribe?format=text" ^
  -H "Content-Type: audio/wav" --data-binary "@recording.wav"

# JSON 内联 base64
curl.exe -X POST "http://127.0.0.1:17391/transcribe" ^
  -H "Content-Type: application/json" ^
  -d "{\"audioBase64\":\"$( [Convert]::ToBase64String([IO.File]::ReadAllBytes('recording.wav')) )\"}"

# OpenAI 兼容（任何支持自定义 base URL 的客户端都能接）
curl.exe -X POST "http://127.0.0.1:17391/v1/audio/transcriptions" ^
  -F "file=@recording.wav" -F "model=sensevoice" -F "language=auto"

# 健康检查
curl.exe http://127.0.0.1:17391/health
```

返回：`{"text":"…","audioSeconds":5.835,"inferenceSeconds":0.467,"sourceRate":16000,"channels":1}`

### 命令行

```powershell
node cli\dictate.cjs samples\sample-zh.wav
node cli\dictate.cjs samples\sample-zh.wav --json
node cli\dictate.cjs recording.wav --language zh
type recording.wav | node cli\dictate.cjs -
```

### 其他程序里使用

- Python：`requests.post("http://127.0.0.1:17391/transcribe", data=wav_bytes, headers={"Content-Type":"audio/wav"})`
- 任何 OpenAI 语音客户端：base URL 设为 `http://127.0.0.1:17391/v1`，模型名随意（如 `sensevoice`）。
- 需要“说完直接输入”的脚本：先录音成 WAV，再调用
  `windows\DictateApp.exe --dictate-file recording.wav`（识别并粘贴到当前窗口）。

---

## 五、配置（config.json）

| 字段 | 说明 |
| --- | --- |
| `server.port` | 服务端口，默认 `17391` |
| `server.threads` | ONNX CPU 线程数，默认 2 |
| `server.language` | 默认语言：`auto/zh/en/ja/ko/yue` |
| `server.warm` | 启动即加载模型（默认 true，首句更快） |
| `server.model/tokens/vad` | 模型路径，默认指向 DSH 的缓存 |
| `hotkey.pttKey` | 按住说话的键，默认 `RightAlt` |
| `hotkey.language` | 热键输入的识别语言 |
| `hotkey.minRecordSeconds` | 短于该时长丢弃（默认 0.35 s） |
| `hotkey.maxRecordSeconds` | 最长录音（默认 120 s） |
| `hotkey.beep` | 开始/结束提示音 |
| `hotkey.overlay` | 底部悬浮提示条 |
| `inject.mode` | `paste`（剪贴板粘贴，兼容性最好）或 `type`（逐字 Unicode 输入） |
| `inject.restoreClipboard` | 粘贴后恢复原剪贴板 |
| `inject.pasteDelayMs` | 粘贴后等待时间 |

改完保存，右键托盘“退出”后重新双击 `VoiceBridge.vbs` 生效。

---

## 六、开机自启 / 停止 / 查看状态

```powershell
# 开机自启（已在当前用户 Startup 目录创建快捷方式）
pwsh -File windows\install-autostart.ps1

# 取消
pwsh -File windows\uninstall-autostart.ps1

# 停止 / 查看状态
pwsh -File windows\stop.ps1
pwsh -File windows\status.ps1
```

---

## 七、故障排查

| 现象 | 处理 |
| --- | --- |
| 托盘提示“识别服务未运行” | 运行 `windows\start.ps1`；看 `logs\server.err.log` |
| 按住右 Alt 无反应 | 看 `logs\dictate.log` 是否有 `ptt key` 行；确认没有被其他软件占用该键；试用 `--hooktest` 诊断模式 |
| 有提示但没有文字 | 目标窗口是管理员权限，或输入法/终端不接受粘贴；把 `inject.mode` 改成 `type` 试试 |
| 识别为空 | 麦克风被静音、离得太远，或说话太短；看悬浮条音量是否跳动 |
| 想换模型精度 | `config.json` 里把 model 指向 `model.onnx`（fp32，需自行下载）并改 `threads` |
| 端口冲突 | 修改 `server.port`，`config.json` 的热键程序会自动跟随 |

日志：`logs\server.log`（服务）、`logs\dictate.log`（热键/录音/注入）。

诊断命令：

```powershell
windows\DictateApp.exe --selftest        # 配置、麦克风、服务健康
windows\DictateApp.exe --hooktest        # 安装钩子并记录 8 秒内所有按键
windows\DictateApp.exe --record --seconds 5 --out test.wav
windows\DictateApp.exe --dictate-file samples\sample-zh.wav
```

---

## 八、实现要点

- **模型复用**：`node_modules` 里的 `sherpa-onnx-node` 与 `sherpa-onnx-win-x64` 直接取自 DSH 安装包
  （`sherpa-onnx-node` 是 Apache-2.0；SenseVoice 模型来自 DSH 的本地缓存，未复制到本目录以外）。
- **推理参数**与原插件一致：16 kHz、80 维特征、`useInverseTextNormalization=1`、Silero VAD
  阈值 0.5 / 静音 0.5 s / 最短 0.25 s / 最长 30 s、首段回补 0.3 s。
- **并发**：推理串行化（识别器非可重入），HTTP 层排队；模型常驻，避免每次加载 2 s。
- **热键**：`WH_KEYBOARD_LL` 低级键盘钩子，只拦截 PTT 键本身；录音用 `waveIn`（16 kHz 单声道 PCM16）。
- **注入**：默认“剪贴板 + Ctrl+V”，粘贴后恢复原剪贴板；失败时回退为逐字 Unicode `SendInput`。
- **不抢焦点**：悬浮条使用 `WS_EX_NOACTIVATE + SW_SHOWNOACTIVATE`，并在开始录音时记住前台窗口，
  注入前必要时切回。

---

## 九、开发说明

- 仓库位置：`F:\open-projects\voice-bridge`（已 `git init`，首提交包含除 `logs/`、`server.pid` 之外的全部运行文件）。
- 运行时不装依赖：`node_modules\sherpa-onnx-node` 与 `sherpa-onnx-win-x64` 是从本机 DSH 安装包中复制出的
  N-API 绑定与原生 DLL（含 ONNX Runtime），因此仓库是自包含的。升级 sherpa 时替换这两个目录即可。
- 改 C# 宿主：编辑 `windows\native\DictateApp.cs`，运行 `pwsh -File windows\build.ps1` 重新编译；
  编译只依赖 Windows 自带的 .NET Framework 4.8 编译器（`csc.exe`），无需 dotnet SDK。
- 改 Node 服务：直接编辑 `server\*.cjs`，`pwsh -File windows\stop.ps1` 后 `start.ps1` 重启即可（无构建步骤）。
- 提交前建议跑一遍：

  ```powershell
  node cli\dictate.cjs samples\sample-zh.wav
  windows\DictateApp.exe --selftest
  ```

- 端口/模型/热键都在 `config.json`；`server\server.cjs` 与 `windows\DictateApp.exe` 启动时读取。
