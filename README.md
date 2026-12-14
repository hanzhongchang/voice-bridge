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

> **自包含现状**：sherpa 运行时（含原生 DLL）在 `node_modules\`；SenseVoice 模型约 231 MB，
> 超过 GitHub 单文件上限，因此不作为 git 对象，而是放在本仓库的 Release 附件 `models-v1`，
> 用 `windows\fetch-models.ps1` 下载到 `models\`。两者都与 DSH 安装包做过 SHA-256 比对，
> 运行时不再读 `%USERPROFILE%\.dsh`，DSH 升级或卸载都不影响本项目。

---

## 二、现在的结构

```
voice-bridge\
├─ server\                本地转写服务（Node，无第三方依赖，内置 sherpa 运行时）
│  ├─ inference.cjs         WAV 解码 / 重采样 / Silero VAD / SenseVoice 推理
│  └─ server.cjs            HTTP：/health、/transcribe、/v1/audio/transcriptions + 识别记录
├─ cli\dictate.cjs         命令行：WAV → 文本（便于管道、脚本、其他 Agent 调用）
├─ models\                 模型目录（Release 附件下载，不入 git；见 fetch-models.ps1）
├─ windows\
│  ├─ DictateApp.exe       全局热键宿主：托盘、按住说话、录音、悬浮提示、注入、设置、识别记录
│  ├─ native\DictateApp.cs 上面程序的 C# 源码（.NET Framework 4.8，csc 编译）
│  ├─ start.ps1 / stop.ps1 / status.ps1
│  ├─ restart-service.ps1  只重启识别服务（不动热键宿主）
│  └─ install-autostart.ps1 / uninstall-autostart.ps1
├─ node_modules\           sherpa-onnx-node + sherpa-onnx-win-x64（与 DSH 同版本）
├─ samples\sample-zh.wav   示例语音（“你好，这是本地语音识别的测试。今天天气不错。”）
├─ docs\                   界面截图（settings.png / records.png）
├─ logs\                   server.log、dictate.log、transcripts.jsonl（识别记录）
├─ config.json             端口、模型路径、热键、注入方式
└─ VoiceBridge.vbs         无窗口启动器（双击即用，也用于开机自启）
```

识别服务只监听 `127.0.0.1`，不对外网开放。

---

## 三、开始使用

> **新机器首次运行**：先拉模型（约 231 MB，私有仓库需要 token；已有 `models\` 会跳过）：
> `pwsh -File windows\fetch-models.ps1 -Token <你的 GitHub token>`

1. 双击 **`VoiceBridge.vbs`**（或运行 `windows\start.ps1`）。托盘出现蓝色麦克风图标，提示“已就绪”。
2. 在任意输入框里**按住右 Alt**，看到底部悬浮条和音量条后说话，**松开**。
3. 松开约 1–2 秒后，识别结果自动粘贴到光标处（原剪贴板内容会恢复）。

托盘右键：暂停/恢复热键、打开配置、打开日志、使用说明、退出。双击托盘也可暂停/恢复。

想改按哪个键：编辑 `config.json` 的 `hotkey.pttKey`，支持
`RightAlt`（默认）、`LeftAlt`、`Alt`、`RightCtrl`、`CapsLock`、`F8`、`F9`、`F10` 或 `"0x"` 开头的虚拟键码。

> 右 Alt 被热键占用期间，AltGr 组合键（部分键盘布局）不可用；改 `pttKey` 即可避开。
> 对**以管理员身份运行的窗口**，普通权限程序无法注入按键：请同样以管理员启动本程序，或改用该窗口的粘贴。

---

## 四、界面：设置与识别记录

托盘右键菜单里的两项，只读写本机的 `config.json` 与 `logs\transcripts.jsonl`。

### 设置…

![设置窗口](docs/settings.png)

- **识别服务**：端口、CPU 线程数、默认语言、启动时是否预加载模型；模型路径为只读展示（仓库自带）。
- **全局热键**：按住说话的键、识别语言、最短/最长录音、提示音、底部悬浮条。
- **文字输入**：`paste`（剪贴板粘贴）或 `type`（逐字 Unicode）、粘贴后是否恢复原剪贴板、粘贴等待毫秒。
- 保存后**热键与注入设置立即生效**；端口、线程、默认语言、预加载这类服务设置会询问是否立即重启识别服务
  （调用 `windows\restart-service.ps1`，只重启服务，热键宿主不受影响）。
- 保存写回的就是 `config.json`，字段与下一节一一对应；界面没暴露的字段（如 `maxBodyBytes`）仍可直接编辑文件。

### 识别记录…

![识别记录窗口](docs/records.png)

- 服务端每次识别追加一行到 `logs\transcripts.jsonl`：时间、来源（`hotkey` / `file` / `api`）、
  音频时长、推理耗时、文本；失败请求也会记下错误原因，方便排查。
- 窗口按时间倒序显示最近 500 条：刷新、复制选中、打开原始文件、清空记录；双击某行即复制该条文本。
- 文件超过 4 MB 自动轮转为 `transcripts.jsonl.1`，不会无限增长。

---

## 五、作为通用能力调用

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

## 六、配置（config.json）

| 字段 | 说明 |
| --- | --- |
| `server.port` | 服务端口，默认 `17391` |
| `server.threads` | ONNX CPU 线程数，默认 2 |
| `server.language` | 默认语言：`auto/zh/en/ja/ko/yue` |
| `server.warm` | 启动即加载模型（默认 true，首句更快） |
| `server.model/tokens/vad` | 模型路径，默认 `models\...`（相对项目根解析，也支持绝对路径） |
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

## 七、开机自启 / 停止 / 查看状态

```powershell
# 开机自启（已在当前用户 Startup 目录创建快捷方式）
pwsh -File windows\install-autostart.ps1

# 取消
pwsh -File windows\uninstall-autostart.ps1

# 停止 / 查看状态
pwsh -File windows\stop.ps1
pwsh -File windows\status.ps1

# 只重启识别服务（改完配置又不想重启热键宿主时）
pwsh -File windows\restart-service.ps1

# 新机器拉取模型（约 231 MB，已存在则跳过）
pwsh -File windows\fetch-models.ps1 -Token <你的 GitHub token>
```

---

## 八、故障排查

| 现象 | 处理 |
| --- | --- |
| 托盘提示“识别服务未运行” | 运行 `windows\start.ps1`；看 `logs\server.err.log` |
| 按住右 Alt 无反应 | 看 `logs\dictate.log` 是否有 `ptt key` 行；确认没有被其他软件占用该键；试用 `--hooktest` 诊断模式 |
| 有提示但没有文字 | 目标窗口是管理员权限，或输入法/终端不接受粘贴；把 `inject.mode` 改成 `type` 试试 |
| 识别为空 | 麦克风被静音、离得太远，或说话太短；看悬浮条音量是否跳动 |
| 想换模型精度 | `config.json` 里把 model 指向 `model.onnx`（fp32，需自行下载）并改 `threads` |
| 端口冲突 | 修改 `server.port`，`config.json` 的热键程序会自动跟随 |
| 改了设置想换按键 | 设置窗口保存后热键立即生效；端口/线程/语言这类改动会提示重启识别服务 |
| 想回看刚才识别了什么 | 托盘「识别记录…」，或直接看 `logs\transcripts.jsonl` |
| 设置或记录窗口打不开 | 运行 `windows\DictateApp.exe --uicheck`，看 `logs\dictate.log` 里的结果 |

日志：`logs\server.log`（服务）、`logs\dictate.log`（热键/录音/注入）。

诊断命令：

```powershell
windows\DictateApp.exe --selftest        # 配置、麦克风、服务健康
windows\DictateApp.exe --hooktest        # 安装钩子并记录 8 秒内所有按键
windows\DictateApp.exe --record --seconds 5 --out test.wav
windows\DictateApp.exe --dictate-file samples\sample-zh.wav
windows\DictateApp.exe --uicheck         # 构造设置/记录窗口并校验配置往返
windows\DictateApp.exe --shot docs       # 把两个窗口渲染成 PNG（文档用）
```

---

## 九、实现要点

- **自包含**：`node_modules` 里的 `sherpa-onnx-node` 与 `sherpa-onnx-win-x64` 复制自 DSH 安装包，
  SenseVoice / Silero 模型复制到仓库的 `models\`（复制时做过 SHA-256 比对）。运行时不再读
  `%USERPROFILE%\.dsh`，DSH 升级或卸载都不影响本项目（`sherpa-onnx-node` 为 Apache-2.0）。
- **推理参数**与原插件一致：16 kHz、80 维特征、`useInverseTextNormalization=1`、Silero VAD
  阈值 0.5 / 静音 0.5 s / 最短 0.25 s / 最长 30 s、首段回补 0.3 s。
- **并发**：推理串行化（识别器非可重入），HTTP 层排队；模型常驻，避免每次加载 2 s。
- **识别记录**：响应前追加一行 JSONL（含来源与耗时）；写日志失败不影响识别，超过 4 MB 自动轮转。
- **热键**：`WH_KEYBOARD_LL` 低级键盘钩子，只拦截 PTT 键本身；录音用 `waveIn`（16 kHz 单声道 PCM16）。
- **注入**：默认“剪贴板 + Ctrl+V”，粘贴后恢复原剪贴板；失败时回退为逐字 Unicode `SendInput`。
- **不抢焦点**：悬浮条使用 `WS_EX_NOACTIVATE + SW_SHOWNOACTIVATE`，并在开始录音时记住前台窗口，
  注入前必要时切回。

---

## 十、开发说明

- 仓库位置：`F:\open-projects\voice-bridge`（已 `git init`，首提交包含除 `logs/`、`server.pid` 之外的全部运行文件）。
- 运行时不装依赖：`node_modules\sherpa-onnx-node` 与 `sherpa-onnx-win-x64` 是从本机 DSH 安装包中复制出的
  N-API 绑定与原生 DLL（含 ONNX Runtime），因此仓库是自包含的。升级 sherpa 时替换这两个目录即可。
- 模型约 231 MB，超过 GitHub 单文件上限，所以 `.gitignore` 排除了 `models\`，改由 Release 附件
  `models-v1` 分发，`windows\fetch-models.ps1` 负责下载。克隆后未拉模型时，服务启动会直接报
  `Speech model file is missing`，按上面脚本补齐即可。
- 改 C# 宿主：编辑 `windows\native\DictateApp.cs`，运行 `pwsh -File windows\build.ps1` 重新编译；
  编译只依赖 Windows 自带的 .NET Framework 4.8 编译器（`csc.exe`），无需 dotnet SDK。
- 改 Node 服务：直接编辑 `server\*.cjs`，`pwsh -File windows\stop.ps1` 后 `start.ps1` 重启即可（无构建步骤）。
- 提交前建议跑一遍：

  ```powershell
  node cli\dictate.cjs samples\sample-zh.wav
  windows\DictateApp.exe --selftest
  ```

- 端口/模型/热键都在 `config.json`；`server\server.cjs` 与 `windows\DictateApp.exe` 启动时读取。
