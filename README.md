# 轻格手写 LitheTouch（Windows 悬浮手写 / 输入法）

- 当前版本：**0.1.00**
- 适用环境：Windows 7 SP1 / 8 / 10 / 11（需 .NET Framework 4.8）
- 许可证：[MIT](LICENSE)

> 产品名：中文「轻格手写」 / 英文「LitheTouch」。下文历史发布记录中出现的 `HandwritingIme.exe` 为旧名，
> 新构建产物名为 `LitheTouch.exe`，内部 C# 命名空间 / 程序集名保留 `HandwritingIme` 以兼容既有代码。

一个常驻系统托盘的 Windows 多模式输入小工具，界面布局严格参考「多文输入法」复刻（配色与质感自定）：按热键在鼠标附近呼出一块置顶悬浮板，
支持 **手写 / 拼音 / 笔画 / 英文** 四种模式，并新增**语音输入**；所有输入方式共用一条候选条和
同一条上屏管线（`TextCommitService`），把文字直接注入到**呼出输入板之前**的那个焦点窗口。

- 技术栈：C# / .NET Framework 4.8 / WPF（`net48`）+ Tablet PC 手写识别（`Microsoft.Ink`）
- 目标系统：Windows 7 SP1 / Windows 8 / Windows 10 / Windows 11（需 .NET Framework 4.8）
- 拼音引擎：纯 C# Trie + DP 最大概率音节切分，带全拼 / 简拼 / 前缀 / 模糊音 / 用户词频
- 笔画引擎：五笔画（横竖撇点折）+ 通配，单字与词组编码
- 识别后端：**双引擎**——优先系统 Tablet PC 识别器，失败 / 无候选时回退 PaddleOCR（外置本地服务，rec-only 手写识别，离线运行）；接口可插拔，另预留 ONNX 占位实现
- 语音输入：麦克风按钮 → WASAPI 16 kHz / 单声道采集 → SAPI 或 Whisper 本地识别 → 同一条上屏管线；音频只在本地处理
- 第三方依赖：`CommunityToolkit.Mvvm`、`H.NotifyIcon.Wpf`、`NAudio`、`System.Speech`、`Whisper.net`，全部 MIT，无任何需要商业授权的库
- 词库许可：jieba / pinyin-data / phrase-pinyin-data / chinese-xinhua / cnchar-order，全部 MIT，
  详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)

---

## 0. 开源版与官方授权版

- **本公开仓库是社区版**：包含 `HandwritingIme.Core`、WPF 界面、社区授权桩 `CommunityLicenseService`，
  默认不启用授权解锁、不写入激活文件、不携带任何验签密钥。
- **官方授权版**由私有覆盖提供：`HandwritingIme.Licensing`、`LicenseService`、`LicensingTests`、
  测试私钥与 `tools/LicenseGenerator` 授权码生成器均不在公开仓库中。
- 官方授权码分两种：**年费版**（自激活码生成日起一年有效，到期当天仍可用）与 **终身版**（永久有效）；旧版购买/赠送码自动按终身版兼容，不会失效。
- 构建命令：
  - 社区版：`powershell -ExecutionPolicy Bypass -File .\build.ps1`
  - 官方版（需私有覆盖）：`powershell -ExecutionPolicy Bypass -File .\build.ps1 -OfficialBuild`
  - 官方安装包（需私有覆盖 + Inno Setup）：`powershell -ExecutionPolicy Bypass -File .\build-installer.ps1`
- 社区版设置页仍显示机器码与授权入口，但激活服务明确提示请使用官方版；许可协议与注意事项可正常查看。

---

## 1. 功能一览

| 功能 | 说明 |
| --- | --- |
| 全局热键呼出 | 默认 `Ctrl+Alt+H`，可在设置里按键捕获修改；注册冲突会明确提示 |
| 鼠标位置悬浮 | 面板出现在光标附近，自动避开屏幕边缘，圆角 + 阴影 + 置顶 |
| 不抢焦点 | `WS_EX_NOACTIVATE` + `ShowActivated=false` + `WM_MOUSEACTIVATE → MA_NOACTIVATE`，上屏目标始终是呼出前的焦点窗口 |
| 手写输入 | 鼠标 / 触控笔（支持压感粗细）/ 触摸；实时显示笔画 |
| 模式切换 | 手写 / 拼音 / 笔画 / 英文，工具栏切换；默认 `Ctrl+Alt+M` 循环切换（可配置） |
| 拼音输入 | 全拼、简拼、前缀匹配（`nihao` / `nh` / `nih` → 你好）；DP 最大概率音节切分；候选 8 个/页 |
| 模糊音 | zh/z、ch/c、sh/s、n/l、an/ang、en/eng、in/ing，默认关闭，可逐项开启 |
| 用户词频 | 上屏词自动累加次数，本地 JSON 持久化，常用词上浮；支持自造词 |
| 笔画输入 | 1 横、2 竖、3 撇、4 点/捺、5 折，`*` / `?` / `0` 通配；单字与词组编码 |
| 英文输入 | 前缀单词补全（默认 8 条，词频排序）；句首自动大写、全大写保持、CapsLock 跟随；编辑距离 1 拼写纠正；用户词学习；`don't` / `well-known` 不打断补全 |
| 标点与空格 | 英文 `, . ; : ? ! ) ] } %` 后自动补空格；拼音/笔画空编码时 `, . ? ! : ; ( )` 上屏全角标点 |
| 语音输入 | 工具栏「语音」按钮开始录音；录音中显示脉冲、波形与实时识别文字；支持 SAPI 与 Whisper 两种本地后端 |
| 语音结束处理 | 可直接上屏，或进入候选条 + 评审框（分句候选）；Esc 取消录音且不产生任何文本 |
| 语音安全 | 静音 1.6 秒自动结束；最长录音默认 60 秒；音频只在本机内存中处理，不落盘、不上传 |
| 语音后端缺失 | 未安装中文语音包 / 未配置 Whisper 模型时给出明确错误码与安装、下载引导 |
| 编辑 | 撤销一笔（Backspace / Ctrl+Z）、清空；编码模式 Esc 先清空编码再隐藏 |
| 书写模式 | 单字模式 / 连续书写模式（按横向间距切字，Windows Ink 负责整行识别） |
| 候选条 | 横向候选条，默认前 8 个（1~20 可配置），点击或按数字键 1~9 上屏，空格 = 首选，Enter = 重新识别 |
| 候选翻页 | 默认逗号/句号翻页，可改为 ←/→；`[` `]` 也可翻页；页码显示在编码行 |
| 候选首项高亮 | 第一候选使用主题强调色背景 + 白字 |
| 空码提示 | 编码为空 / 无候选时显示明确提示，不静默失败 |
| 上屏 | `SendInput` 逐字符注入 Unicode；自动模式下失败/受限时回退「剪贴板 + Ctrl+V」 |
| 托盘 | 显示/隐藏、悬浮球开关、设置、退出；左键点击图标切换面板；图标为内嵌多尺寸 `app.ico`（16/24/32/48/64/256） |
| 按模式分区 | 手写只留画布+候选条；拼音/笔画/英文显示各自键盘 + 编码行 + 候选条；数字/符号面板另算，窗口高度随模式切换 |
| 虚拟键盘 | 触屏软键盘：26 键 QWERTY、9 键 T9、五笔画、3×4 数字、标点三页；全部 5 行同规格、按键 ≥ 40 DIP、四档尺寸、长按连续删除、可折叠 |
| 九键拼音 | 数字串 → 多对多音节展开（`94264` 同时给出 xiang / zhang…）→ 复用现有词库排序；26 键 / 9 键一键切换并记住 |
| 悬浮球 | 置顶半透明圆形按钮：拖动吸边（24 DIP 阈值）、单击展开手写板、右键菜单、位置持久化（DIP + 物理像素），可设置开机不显示 |
| 键盘钩子放行 | 默认只在必要时拦截：Esc、能选中候选的数字键、多页时的翻页键、有编码时的退格/空格/回车；字母等可打印字符始终交给目标窗口 |
| 识别提速 | 增量维护 WinRT 旧笔迹容器（撤销/清空才重建）、采样抽稀 1.5 DIP、防抖 + 取消旧识别、单例复用 builder；耗时可写入 error.log |
| 设置 | 热键、模式切换热键、默认模式、候选数、英文补全/建议条数/拼写纠正/句首大写、面板宽高、主题、上屏方式、书写模式、模糊音、翻页键、识别后端、自动识别 |
| 持久化 | `%APPDATA%\HandwritingIme\settings.json` + `user-pinyin.json` + `user-english.json`（损坏/无权限时回退默认值） |

---

## 2. 目录结构

```
handwriting-ime/
├─ HandwritingIme.sln
├─ Directory.Build.props            按 $(OS) 把 obj/bin 分流到 artifacts/win 与 artifacts/linux
├─ .gitattributes                   脚本换行符（CRLF/LF）与数据文件不转换的规则
├─ build.ps1                        PowerShell 构建脚本（restore → test → publish 单文件）
├─ README.md
├─ THIRD-PARTY-NOTICES.md           数据来源 / 许可证 / 修改说明
├─ tools/
│  ├─ fetch-data.py                 下载并生成中文词库、注音、笔顺数据（权威实现）
│  ├─ fetch-english-data.py         下载并生成英文词频数据
│  ├─ fetch-data.ps1                Windows 下载入口（调用 Python 生成）
│  └─ fetch-whisper-model.ps1       下载 Whisper ggml 模型（模型不入库，可选）
├─ docs/
│  └─ ACCEPTANCE-CHECKLIST.md       Windows 实机验收清单（必须逐项过）
└─ src/
   ├─ HandwritingIme.Core/          纯逻辑库（net48）
   │  ├─ Data/                      运行期数据（详情见“词库许可”）
   │  │  ├─ pinyin/                  lexicon.txt.gz / syllables.txt / chars.txt
   │  │  ├─ stroke/                  codes.txt / entries.txt.gz
   │  │  ├─ english/                 frequency.txt.gz（英文词频）
   │  │  ├─ licenses/                上游许可证原文（MIT / SCOWL / Google 说明）
   │  │  └─ sources.json             上游 URL、SHA-256、生成数量
   │  ├─ Models/
   │  │  ├─ InkPoint.cs             采样点（坐标/压感/时间戳）
   │  │  ├─ InkStroke.cs            一笔（不可变，含包围盒、长度）
   │  │  ├─ RectD.cs                平台无关矩形
   │  │  ├─ RecognitionCandidate.cs 候选（文本/得分/来源/名次）
   │  │  ├─ HotkeyGesture.cs        热键数据（修饰键 + VK）
   │  │  ├─ InjectionModels.cs      上屏上下文 / 决策 / 通道
   │  │  ├─ WritingMode.cs          单字 / 连续
   │  │  ├─ InputMode.cs            手写 / 拼音 / 笔画 / 英文
   │  │  ├─ FuzzyPinyinOptions.cs   7 项模糊音开关
   │  │  ├─ PinyinModels.cs         切分 / 候选 / 分页模型
   │  │  ├─ SpeechModels.cs         语音后端/错误码/结果模式/后端目录
   │  │  ├─ VirtualKeyboardModels.cs 虚拟键盘按键 / 行 / 页面 / 档位模型
   │  │  └─ AppSettings.cs          设置 POCO + Normalize() 夹取
   │  ├─ Recognizers/
   │  │  ├─ IRecognizer.cs          可插拔手写识别接口 + 请求/结果/可用性
   │  │  └─ ISpeechRecognizer.cs    可插拔语音接口 + 部分/最终/错误事件
   │  └─ Services/
   │     ├─ PinyinSyllabifier.cs    DP 最大概率音节切分（含末尾半截音节）
   │     ├─ PinyinLexicon.cs        音节 Trie / 简拼 Trie 构建与查询
   │     ├─ PinyinEngine.cs         全拼 + 简拼 + 前缀 + 模糊音 + 用户词频排序
   │     ├─ PinyinFuzzy.cs          模糊音等价形式
   │     ├─ TokenTrie.cs            紧凑 Trie（首子节点/兄弟链表 + 最佳优先遍历）
   │     ├─ UserPinyinDictionary.cs 用户词频 / 自造词 JSON 持久化
   │     ├─ StrokeEngine.cs         五笔画 / 通配 / 单字与词组查询
   │     ├─ CandidatePager.cs       候选分页（默认 8 个/页）
   │     ├─ PunctuationService.cs   中英标点切换 + 符号面板
   │     ├─ SpeechPostProcessor.cs  语音结果整理（标点/重复词/数字英文/首尾空格）
   │     ├─ SpeechSession.cs        语音状态机 Idle/Recording/Finalizing/Canceled/Error
   │     ├─ SpeechBackendSelector.cs 语音后端选择与错误引导（纯逻辑）
   │     ├─ StrokeProcessor.cs      去重、RDP 抽稀、等距重采样、包围盒、切字
   │     ├─ CandidateRanker.cs      候选去重/加权合并/稳定排序
   │     ├─ CandidateComposer.cs    多行候选笛卡尔组合
   │     ├─ HotkeyParser.cs         热键文本解析/格式化（纯逻辑）
   │     ├─ InjectionPolicy.cs      SendInput / 剪贴板 决策
   │     ├─ PadPlacement.cs         鼠标附近定位 + 工作区夹取
   │     ├─ VirtualKeyboardLayouts.cs 26 键 / 9 键 / 数字 / 标点布局与键位尺寸（纯逻辑）
   │     ├─ T9PinyinEngine.cs       数字串 → 音节 DP 展开 → 复用拼音引擎（纯逻辑）
   │     ├─ KeyboardHookPolicy.cs   钩子放行规则（纯逻辑，可单测）
   │     ├─ FloatingBallPlacement.cs 悬浮球越界夹取 / 吸边 / 恢复位置（纯逻辑）
   │     ├─ RecognitionThrottle.cs  防抖 + 取消代号（纯逻辑）
   │     └─ RecognitionStrokeSync.cs 增量笔迹容器同步判定（纯逻辑）
   ├─ HandwritingIme.App/           WPF 应用（net48）
   │  ├─ App.xaml / App.xaml.cs     组装与生命周期（单实例 Mutex、托盘、热键、钩子、悬浮球、后台加载词库）
   │  ├─ Assets/app.ico             多尺寸托盘图标（EmbeddedResource，运行时 IconBitmapDecoder 选帧）
   │  ├─ Views/
   │  │  ├─ HandwritingPadWindow.xaml(.cs)  悬浮手写板（NOACTIVATE，含可折叠虚拟键盘）
   │  │  ├─ VirtualKeyboard.xaml(.cs)       虚拟键盘控件（26 键 / 9 键 / 数字 / 标点）
   │  │  ├─ FloatingBallWindow.xaml(.cs)    悬浮球（拖动吸边、右键菜单）
   │  │  ├─ SettingsWindow.xaml(.cs)       设置窗口（自绘圆角标题栏 + 按键捕获）
   │  │  ├─ Themes/Light.xaml, Dark.xaml   主题资源字典
   │  │  └─ InverseBoolToVisibilityConverter.cs
   │  ├─ ViewModels/
   │  │  ├─ PadViewModel.cs         笔迹/候选/识别/上屏编排 + 键盘按键分发
   │  │  └─ SettingsViewModel.cs    设置校验与保存
   │  ├─ Controls/
   │  │  ├─ StrokeCanvas.cs         自绘手写控件（鼠标/笔/触摸 + 压感 + 1.5 DIP 抽稀）
   │  │  └─ RoundedClip.cs          圆角裁剪附加属性（矩形 ClipToBounds 不裁圆角）
   │  ├─ Recognizers/
   │  │  ├─ WindowsInkRecognizer.cs Windows Ink 实现（CsWinRT）
   │  │  ├─ OnnxRecognizer.cs       ONNX 占位实现（写明接入点）
   │  │  ├─ WindowsSpeechRecognizer.cs SAPI 中文语音识别（推流 + 部分/最终结果）
   │  │  ├─ WhisperSpeechRecognizer.cs Whisper.net 本地模型（录音后整体转写）
   │  │  ├─ SpeechRecognizerFactory.cs 按设置创建语音后端
   │  │  └─ RecognizerFactory.cs    按设置创建手写后端
   │  ├─ Services/
   │  │  ├─ HotkeyService.cs        RegisterHotKey（message-only 窗口）
   │  │  ├─ KeyboardHook.cs         WH_KEYBOARD_LL（面板无焦点也能收数字键/空格/Esc）
   │  │  ├─ AudioCaptureService.cs  WASAPI 采集 → 16 kHz 单声道 16 bit；静音/最长时长
   │  │  ├─ SpeechInputController.cs 语音会话编排（状态机 + 后处理 + UI 线程 marshal）
   │  │  ├─ TextCommitService.cs    目标窗口记录 + 上屏 + 失败回退
   │  │  ├─ TrayService.cs          托盘图标（BitmapSource）与菜单
   │  │  ├─ TrayIconProvider.cs     内嵌 ico 选帧 + 矢量兜底
   │  │  ├─ SettingsService.cs      JSON 读写
   │  │  └─ ThemeService.cs         主题切换
   │  ├─ Interop/                   NativeMethods / WindowInterop / InputSender（全部 P/Invoke）
   │  └─ app.manifest               PerMonitorV2 DPI、asInvoker
   └─ HandwritingIme.Tests/         xUnit 测试（net48，引用 Core）
```

设计原则：**平台相关代码（P/Invoke、WinRT、托盘）只出现在 `Interop/`、`Recognizers/`、`Services/`**，
`HandwritingIme.Core` 不引用任何 Windows 类型，因此笔迹处理、候选排序、热键解析、上屏决策全部可以在 Linux 上单元测试。

---

## 3. 环境要求

**开发/构建**

- .NET SDK 8.0 或更高版本（仅用于编译 net48 目标；需 Windows 构建机）
- net48 + WPF 必须在 Windows 上构建；Linux 交叉编译不再支持
- PowerShell 5.1+（`build.ps1`）

**运行**

- Windows 7 SP1 及以上（x86 / x64；AnyCPU 程序集）
- 中文手写识别可选功能（否则只能提示，无法识别，详见第 4 节）
- 语音输入需要一个可用的麦克风，并允许桌面应用访问麦克风（见 4.2）
- 使用 Whisper 后端时还需要一个 ggml 模型文件（约 75 MiB ~ 3.1 GiB，见 4.2）
- 必须预装 .NET Framework 4.8（安装包会检测，未安装时给出下载地址）

---

## 4. 安装中文识别组件（手写 / 语音）

### 4.1 中文手写识别（Windows Ink）

Windows Ink 的 `InkRecognizerContainer.GetRecognizers()` 在未安装手写识别语言包时返回**空列表**，
此时程序会在手写板状态栏和托盘提示中明确告知，而不会静默失败。

**Windows 11**

1. 设置 → 时间和语言 → 语言和区域
2. 找到「中文(简体，中国)」→ 右侧「…」→ 语言选项
3. 在「语言功能」区域找到「手写」，点击「安装」
4. 等待下载安装完成，重启「手写输入法」

**Windows 10**

1. 设置 → 时间和语言 → 语言
2. 选中「中文(简体)」→ 选项
3. 「手写」→ 下载
4. 安装完成后重启程序

**验证**：安装后托盘 tooltip 会显示「已就绪：Microsoft 中文… 手写识别器」；
也可以在 PowerShell 里运行 `Get-WindowsCapability -Online -Name "Language.Handwriting*"` 查看状态。

> 如果只想识别英文，可安装英文手写包；程序会优先选择名称含「中文 / Chinese / zh」的识别器，
> 找不到时使用系统默认识别器。

### 4.1.1 PaddleOCR 双引擎（离线、rec-only）

精简版 / 工控机镜像常常没装中文手写语言包，Windows Ink 会不可用。为此内置了第二识别引擎
**PaddleOCR**，采用资料推荐的 **rec-only** 路线：手写板写完后整块画布导出成白底二值图，
直接送识别，不做文字框检测（det），省算力、速度更快。

- **默认策略：双引擎**——优先 Windows Ink，失败 / 无候选时自动回退 PaddleOCR；两边都有结果时合并候选去重排序。
- **模型外置**：PaddleOCR 运行时与模型不打包进 exe（保持单文件轻量），放在 `models/paddleocr/`，
  由一键脚本启动本地 HTTP 服务（`127.0.0.1:8868`，仅本机、离线、不上传笔迹）。
- **启动方式**：
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\tools\start-paddleocr.ps1
  ```
  首次运行脚本会创建 venv 并安装 `paddleocr` / `paddlepaddle` / `Pillow`（CPU 版即可），
  模型由 PaddleOCR 自动下载。端口 / 语言可用 `-Port` / `-Lang` 参数或环境变量调整。
- **设置**：`设置 → 手写识别 → 识别后端` 可选「双引擎 / 仅 Windows Ink / 仅 PaddleOCR / ONNX(占位)」；
  「PaddleOCR 本地服务地址」可改服务端口。服务未启动时双引擎会自动只用 Windows Ink，不会报错阻塞输入。
- **模型选择**：收银 / 工控场景建议用 `small` 中文模型（速度与精度均衡）；追求极致速度可换 `tiny`。
  固定画布尺寸与线宽、白底二值化已在 `InkToPngRenderer` 里统一预处理，无需手动调。

### 4.2 中文语音识别（SAPI）与 Whisper 模型

语音输入有两个后端，设置里二选一：

**A. Windows 语音识别（SAPI，默认）**

1. 打开 **设置 → 时间和语言 → 语音**
2. 在「语音语言」/「管理语音」里添加「中文(简体)」语音包（Windows 10 也可从
   设置 → 时间和语言 → 语言 → 中文(简体) → 选项 → 语音 安装）
3. 安装完成后重启本程序；程序只使用 `System.Speech.Recognition.InstalledRecognizers()`
   返回的 zh-CN 识别器，**没有**使用已废弃的 `Microsoft.Speech`
4. 若系统里没有中文语音识别器，麦克风会给出明确提示：
   「设置 → 时间和语言 → 语音 → 添加语音 → 中文(简体)，安装中文语音包后重启程序」

**B. Whisper 本地模型（需下载，模型不入库）**

```powershell
# 默认下载 small（推荐档位，约 466 MiB）到 .\models\
powershell -ExecutionPolicy Bypass -File .\tools\fetch-whisper-model.ps1

# 低配机器用 base，追求准确率用 medium / large-v3
.\tools\fetch-whisper-model.ps1 -Model base
.\tools\fetch-whisper-model.ps1 -Model large-v3 -Destination D:\models
```

| 档位 | 体积（约） | 建议 |
| --- | --- | --- |
| `tiny` | 75 MiB | 最快、准确率最低，只适合验证链路 |
| `base` | 142 MiB | 低配 CPU / 短句，中文准确率一般 |
| `small` | 466 MiB | **推荐**：中文准确率与速度较均衡 |
| `medium` | 1.5 GiB | 更准，CPU 转写明显变慢 |
| `large-v3` | 3.1 GiB | 最高准确率，建议有独显或较新 CPU |

下载后在 **设置 → 语音输入 → Whisper 模型路径** 选择 `ggml-*.bin`。
模型文件缺失时麦克风会提示重新下载；模型不会打进仓库或发布包。
Whisper 是**非流式**的：录音过程中只有 SAPI 后端能实时出字，Whisper 在结束录音后一次性返回结果。

**麦克风权限**

- Windows 11：设置 → 隐私和安全性 → 麦克风 → 允许桌面应用访问麦克风
- Windows 10：设置 → 隐私 → 麦克风 → 允许桌面应用访问麦克风
- 权限被拒绝 / 没有输入设备时，手写板状态栏会显示对应错误码与系统设置入口。

**隐私说明**：麦克风音频只在进程内存中流转（Whisper 也只在内存里组装 WAV），
不写入磁盘、不上传任何服务器；识别完全在本机完成。程序只在你按下麦克风按钮后采集音频，
停止、静音超时或达到最长录音时长后立即关闭采集。

---

## 5. 构建

### 5.1 Windows（推荐）

```powershell
# 在工程根目录
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

脚本依次执行：检查 .NET SDK → `dotnet restore` → `dotnet test` → `dotnet publish`（net48 多文件目录），
产物在 `artifacts\publish\LitheTouch.exe`，TSF 组件在 `artifacts\publish\tsf\`（中间产物在 `artifacts\win\`）。

可用参数：

```powershell
# 跳过测试
.\build.ps1 -SkipTests

# 构建官方授权版（需私有授权工程）
.\build.ps1 -OfficialBuild

# 指定配置
.\build.ps1 -Configuration Debug
```

手动构建等价命令：

```powershell
dotnet restore HandwritingIme.sln
dotnet test src\HandwritingIme.Tests\HandwritingIme.Tests.csproj -c Release
dotnet publish src\HandwritingIme.App\HandwritingIme.App.csproj -c Release -o artifacts\publish
dotnet publish src\HandwritingIme.Tsf\HandwritingIme.Tsf.csproj -c Release -o artifacts\publish\tsf
dotnet publish src\HandwritingIme.Tsf.Register\HandwritingIme.Tsf.Register.csproj -c Release -o artifacts\publish\tsf
```

### 5.2 Linux 交叉编译（已停止支持）

迁移到 .NET Framework 4.8 后，WPF 工程依赖 Windows 桌面引用程序集与 `Microsoft.Ink.dll`，
无法再在 Linux 上交叉编译。请在 Windows 构建机上执行 `build.ps1`。

### 5.3 双系统共用源码

同一份工程放在两个系统都能访问的分区（常见做法：NTFS 分区，Linux 侧用 `ntfs-3g` 挂载）上时，
源码可以共用，**构建产物不能共用**。仓库里已经用 `Directory.Build.props` + `.gitattributes` 处理了大部分坑，
剩下的需要在本机做一次性设置。

**1）`obj/`、`bin/` 按宿主系统分开**

`Directory.Build.props` 会按 `$(OS)` 自动改路径，不需要手工传参：

| 宿主系统 | `$(OS)` | 中间目录（obj） | 输出目录（bin） |
| --- | --- | --- | --- |
| Windows | `Windows_NT` | `artifacts\win\obj\<工程名>\` | `artifacts\win\bin\<工程名>\` |
| Linux / macOS | `Unix` | `artifacts/linux/obj/<工程名>/` | `artifacts/linux/bin/<工程名>/` |

`artifacts/` 已加入 `.gitignore`。两个系统各建各的目录，互不覆盖；
`dotnet clean` 或删 `artifacts/` 也只影响当前系统的那一半（注意：删掉整个 `artifacts/` 会让另一个系统下次全量重编）。

之所以必须分开：`project.assets.json`（NuGet 还原结果）、XAML 生成的 `.g.cs`、`*.AssemblyInfo.cs`、
RID 相关的引用列表都是宿主相关的；混用会出现 `CS0579 特性重复`、找不到 `Microsoft.Windows.SDK.NET`、
甚至文件被对方进程锁住。**不要为了省空间把 `artifacts/` 做成软链接共享。**

从旧版本（`bin/` 在工程目录里）升级时，先删掉遗留目录，否则旧 `obj/*.AssemblyInfo.cs` 会被
通配符再次编译进来，报 `CS0579 特性重复`：

```bash
rm -rf src/*/bin src/*/obj
```

**2）Git 设置（两个系统都要设一次）**

NTFS 挂载到 Linux 后，`ntfs-3g` 给出的权限位不可靠（通常整盘显示 `777` 或统一 `uid/gid`），
Git 会把它当成"所有文件都 chmod 过"，从而把没改过的文件标记成 modified：

```bash
git config core.fileMode false   # 忽略权限位变化（关键，否则 diff 一片红）
git config core.autocrlf input   # 提交时把 CRLF 统一成 LF，检出时按 .gitattributes 决定
```

Windows 上同样执行 `git config core.autocrlf input`（**不要用 `true`**，否则 `*.sh` 也会被转成 CRLF）。
真正的换行符策略写在 `.gitattributes` 里：`*.ps1` 强制 CRLF、`*.sh` 强制 LF、源码统一 LF，
`src/HandwritingIme.Core/Data/` 下的数据文件与 `*.gz` 标记为 `-text`，逐字节保留
（这些文件在 `sources.json` 里记了 SHA-256，被换行转换就校验不过）。

已经克隆的仓库改完设置后，建议重新规范化一次：

```bash
git rm --cached -r . && git reset --hard
```

**3）`ntfs-3g` 挂载注意事项**

```bash
# /etc/fstab 示例：把 Windows 的 D: 挂到 /mnt/dev
UUID=XXXXXXXXXXXX /mnt/dev ntfs-3g defaults,uid=1000,gid=1000,umask=022,big_writes,windows_names 0 0
```

- **权限位没有意义**：`chmod`/`chown` 作用不到真实 ACL 上，`core.fileMode false` 就是为此设的；
  可执行位也靠不住，脚本请用 `bash ./xxx.sh` 或 `dotnet run` 显式调用，别依赖 `./xxx.sh`。
- **大小写不敏感**：NTFS 默认不分大小写，`Foo.cs` 和 `foo.cs` 在 Linux 上会被当成同一个文件。
  改文件名只改大小写（`PadView.cs` → `padView.cs`）时 Git 会漏掉，必须 `git mv A.cs tmp && git mv tmp a.cs`。
  挂载时加 `windows_names` 可防止写入 Windows 非法字符的文件名。
- **符号链接不可用**：`ntfs-3g` 默认不创建 `ln -s`（会报 `Operation not supported`）。
  本工程不依赖符号链接；如果你本地想软链 `models/` 或 `tools/.cache/`，请放到 ext4 的 `$HOME` 下。
- **性能**：`ntfs-3g` 是用户态驱动，`dotnet build`（大量小文件 IO）比 ext4 慢几倍。
  想要更快，把工程放 ext4、只在需要时用 git 同步；或者接受慢一些，但**不要**把 `artifacts/` 放到 ext4
  再软链回来，跨文件系统的构建容易出怪问题。
- **不要双系统同时挂载写同一份工作区**：Windows 快速启动/休眠会留下脏 NTFS，Linux 侧建议只读或先
  `ntfsfix`；同时写同一棵源码树会直接损坏 `.git`。

**4）不要共用的东西**

| 项目 | 位置 | 原因 |
| --- | --- | --- |
| `bin/` / `obj/` / `artifacts/` | 工程目录 | 已在 5.3-1 分流，跨系统复用必炸 |
| NuGet 全局缓存 | `~/.nuget/packages`（Windows：`%USERPROFILE%\.nuget\packages`） | 里面按宿主/RID 解包，跨系统共享会拿到错误的原生库；各系统独立缓存即可 |
| 用户设置 `%APPDATA%\HandwritingIme\settings.json` | 各系统自己的用户目录 | 热键、主题、语音后端、模型路径都是宿主相关的绝对路径，互相污染后会出现"设置无故被改" |
| Whisper 模型 `models/` | 工程目录（已在 `.gitignore`） | 文件大（数百 MiB），两边各放一份或放到 ext4 上按需复制 |
| `.vs/`、`*.user`、`bin` 下的 `.pdb` | 工程目录 | IDE 状态与调试符号是宿主/路径相关的 |

---

## 6. 使用说明

### 6.1 基本流程

1. 启动 `HandwritingIme.exe`，托盘出现图标（首次启动可配置是否自动显示面板）。
2. 在任意程序（记事本、浏览器输入框、VSCode、Word…）中把光标放到要输入的位置。
3. 按 `Ctrl+Alt+H`（或点击托盘图标），鼠标附近弹出手写板。
4. 用鼠标 / 触控笔 / 手指书写（默认停笔 650ms 自动识别，也可按 Enter 手动识别）。
5. 候选条出现后：
   - 点击候选字，或按 `1`~`9` 选择，或按 `空格` 取第一个 → 文字注入到第 3 步的焦点窗口。
   - `Backspace` / `Ctrl+Z` 撤销一笔，`Esc` 隐藏面板。
6. 上屏后自动清空笔迹，可继续写下一个字；连续模式会一次识别整行，候选是整段文本（单字模式只取识别结果的首个字）。

### 6.2 四种模式与快捷键

| 模式 | 输入方式 | 上屏 / 翻页 | 说明 |
| --- | --- | --- | --- |
| 手写 | 鼠标 / 触控笔 / 触摸 | `1~9` 选候选，空格首选，Enter 重新识别 | 原有手写流程 |
| 拼音 | `a~z` 全拼 / 简拼 / 前缀，`'` 分隔 | `1~9` 选候选，空格首选，`,` `.` 或 `←` `→` 翻页 | 空编码时 `, .` 上屏 `，。` |
| 笔画 | `1~5` 五笔画，`0` / `*` / `?` 通配 | 空格首选，`,` `.` 或 `←` `→` 翻页 | 点击候选也可上屏 |
| 英文 | 键入前缀出单词候选；空格/回车/数字上屏 | 点击候选或中文标点 / ASCII 符号面板 | 拦截字母、标点、数字；Ctrl/Alt 放行 |

- `Esc`：录音中取消语音；有编码时先清空编码，再按一次隐藏面板。
- 模式切换：工具栏四个按钮，或默认 `Ctrl+Alt+M` 循环切换（可在设置里改）。
- 默认模式：设置 →「默认输入模式」；每次呼出面板时回到该模式。
- 候选数 / 翻页键 / 模糊音：均在设置中调整，与手写模式共用。
- 语音：工具栏右侧「语音」按钮开始/停止录音（不是输入模式，四种模式下都可用）。

### 6.3 热键自定义

托盘右键 →「设置」→ 点击热键输入框 → 直接按下组合键（至少包含 Ctrl / Alt / Shift / Win 之一）→ 保存。
写入失败（被其他程序占用）会弹出提示，并自动保留原热键。

### 6.4 设置项

| 设置 | 说明 |
| --- | --- |
| 热键 | 默认 `Ctrl+Alt+H` |
| 模式切换热键 | 默认 `Ctrl+Alt+M`，循环切换四种模式 |
| 默认输入模式 | 手写 / 拼音 / 笔画 / 英文 |
| 候选字数量 | 1~20，默认 8（拼音每页同样使用该数量） |
| 面板尺寸 | 宽 320~1200、高 180~800（DIP） |
| 主题 | 浅色 / 深色，实时生效 |
| 上屏方式 | 自动（默认）/ 仅 SendInput / 仅剪贴板 |
| 默认书写模式 | 单字 / 连续 |
| 候选翻页键 | 逗号句号 / 左右方向键 |
| 模糊音 | zh/z、ch/c、sh/s、n/l、an/ang、en/eng、in/ing，默认全关 |
| 识别后端 | Windows Ink / ONNX（占位） |
| 停笔自动识别 | 开 / 关，延迟 150~5000ms，默认 220ms（原 650ms，为“出候选慢”下调） |
| 虚拟键盘 | 拼音 / 笔画 / 英文各自是否展开、按键档位（40 / 46 / 54 / 62 DIP，键盘抬头行的 A- / A+ 亦可调）、拼音键盘布局（26 键 / 9 键） |
| 键盘挂钩 | 按需拦截（默认）/ 同时接管字母（物理键盘打拼音）/ 完全关闭 |
| 悬浮球 | 显示 / 隐藏（关闭后开机不显示）；位置与吸边状态自动保存 |
| 识别耗时日志 | 关 / 开；开启后每次识别写一行 `[recognize] ticket=… elapsed=…ms` 到 error.log |
| 语音后端 | Windows 语音识别（SAPI）/ Whisper 本地模型 |
| 最长录音时长 | 15~300 秒，默认 60 秒；到点自动结束 |
| 识别结束后 | 直接上屏 / 先进候选条与评审框 |
| Whisper 模型路径 | `ggml-*.bin` 文件路径；模型不入库，缺失时提示下载 |

### 6.5 上屏策略（自动模式）

1. 有呼出前记录的前台窗口 → 先用 `SendInput`（`KEYEVENTF_UNICODE`）逐字符注入；
2. 没有记录到目标窗口 / 上次 SendInput 失败 / 目标窗口是管理员权限而本程序不是 → 自动改用剪贴板 + `Ctrl+V`；
3. 剪贴板被占用会重试 5 次，仍失败会在状态栏提示。

---

## 7. 模式说明

### 7.1 拼音

- **全拼 / 简拼 / 前缀**：`nihao`、`nh`、`nih` 都能命中「你好」。
  - 全拼走「音节 Trie」：输入先被 DP 切成 `ni + hao`，再沿 Trie 找词；
  - 简拼走「首字母 Trie」：`nh` 直接按每个音节的首字母匹配；
  - 前缀匹配：末音节允许半截（`nih` → `ni + h`），Trie 在 `h` 开头的子节点里找。
- **DP 切分**：`PinyinSyllabifier` 用音节一元词频做最大概率路径，保留前 K 条路径
  （例如 `xian` 同时保留 `xian` 与 `xi + an`，所以「先」和「西安」都能出）。
- **多音字**：词组优先使用 phrase-pinyin-data；单字收录全部读音；未收录词组按词长限制变体。
- **模糊音**：对切分后的音节生成等价形式（`zh/z`、`ch/c`、`sh/s`、`n/l`、`an/ang`、`en/eng`、`in/ing`），
  默认关闭，可在设置中逐项开启。
- **排序**：整词词频 → 是否完全匹配 → 简拼/前缀惩罚 → 用户词频加成；第一候选高亮。
- **用户词频 / 自造词**：上屏后写入 `%APPDATA%\HandwritingIme\user-pinyin.json`，
  格式为 `{ "version": 1, "words": { "你好": { "pinyin": "ni hao", "count": 3, ... } } }`；
  输入过的词按次数上浮，也可通过 `UserPinyinDictionary.AddWord` 写入自造词。

```csharp
var engine = new PinyinEngine(PinyinLexicon.Instance, fuzzy: new FuzzyPinyinOptions { ZhZ = true });
var page = engine.QueryPage("nih", pageIndex: 0, pageSize: 8);
// page.Items[0].Text == "你好"
```

#### 7.1.1 九键（T9）

- 键盘抬头行的 `9键 / 26键` 按钮切换布局，选择写入 `settings.json`（`PinyinKeyboardLayout`）。
- 数字键映射与手机一致：`2=abc 3=def 4=ghi 5=jkl 6=mno 7=pqrs 8=tuv 9=wxyz`，`0` 为空格。
- **不是把字母换成数字**：`T9PinyinEngine` 先用「音节 → 数字串」索引对数字串做 DP 切分，
  一个数字串会展开成多条音节组合（`94264` → `xiang` / `zhang` / `xiao` …），
  末尾数字还支持半截音节（前缀）匹配；每条展开再交给 `PinyinEngine` 查询，
  复用同一套词频、简拼/前缀惩罚与用户词频排序，最后按展开可信度合并、去重并截断到候选池上限。
- 只接受 `2-9`；`0`（空格）、`1`、标点会被忽略，避免无解输入。

```csharp
var t9 = new T9PinyinEngine(pinyinEngine, PinyinLexicon.Instance.SyllableFrequencies);
var result = t9.Query("94264", maxCandidates: 60);
// result.Candidates 里同时有「香」「张」；result.CodeDisplay == "94264 · xiang"
```

### 7.2 笔画

- 编码：`1` 横、`2` 竖、`3` 撇、`4` 点/捺、`5` 折；`0` / `*` / `?` 为通配。
- 单字取笔顺码前缀；词组取各字笔顺码直接相连（例如「你好」= `3235234531521`）。
- 候选按「完全匹配 → 词频 → 单字优先」排序；`*` 可占任意一位。
- 数据覆盖 7,298 字（按 jieba 词频加权约 99.6%），词组 30,000 条。

### 7.3 英文

- 键入前缀即出单词候选（默认 8 条，按词频排序）；空格 / 回车 / 数字键上屏，点击候选同样上屏。
- 选中候选后自动补一个空格；默认转小写，Shift 首字母大写、逐字大写保持全大写、CapsLock 全大写。
- 句首自动大写（可关）；`. ! ?` 提交后下一个单词回到句首状态。
- 没有补全时给出编辑距离 1 的拼写建议（含相邻字母交换，如 `teh → the`），可关。
- 撇号与连字符留在单词内部：`don't`、`well-known` 不会打断补全。
- 英文标点 `, . ; : ? ! ) ] } %` 后自动补空格；`(` `[` `{` 等不补。
- 实际上屏的英文词写入 `user-english.json`，下次查询时优先上浮。
- 面板保留中文标点与 ASCII 符号两组，点击即上屏；ASCII 标点同样套用空格规则。
- 拼音/笔画模式下，编码为空时按 `, . ? ! : ; ( )` 会自动上屏全角中文标点；
  编码非空时 `, .` 用于翻页（可在设置改为 ←/→）。

### 7.4 共享候选条与上屏

四种模式只维护一份 `Candidates` 集合与一个 `TextCommitService`：
拼音/笔画查询结果先进入候选池，再按当前候选数分页；手写识别结果直接进入同一候选条。
点击、数字键、空格最终都走 `CommitCandidateAsync → TextCommitService.CommitAsync`，
因此上屏策略（SendInput / 剪贴板回退）与手写模式完全一致。

---

### 7.5 语音输入

**流程**

1. 在任意窗口放好光标，按 `Ctrl+Alt+H` 呼出面板（会记录上屏目标）。
2. 点工具栏「语音」→ 授权麦克风（首次）→ 面板画布区域变为录音面板：
   脉冲指示、实时波形、SAPI 的部分识别文字。
3. 再次点「停止」、静音 1.6 秒或达到最长录音时长后，进入「正在识别…」。
4. 结果处理：
   - **直接上屏**（默认）：整理后的文本立刻通过 `TextCommitService` 注入目标窗口；
   - **先进候选条 / 评审框**：整段文本进入候选条（首候选 = 整段，其余为分句），
     同时显示评审面板；点候选或「上屏」注入，点「编辑…」可在单独窗口修改后再上屏，点「取消」丢弃。
5. 录音中按 `Esc`：立即取消，**不产生任何文本**；隐藏面板同样取消。

**后端差异**

| 后端 | 实时文字 | 结束延迟 | 前置条件 |
| --- | --- | --- | --- |
| SAPI（System.Speech） | 有（部分结果） | 低 | 安装中文语音包 |
| Whisper.net | 无（录音结束才转写） | 取决于模型与 CPU，通常 0.5~5 秒 | 下载 ggml 模型并填路径 |

**后处理（`SpeechPostProcessor`，纯 Core、可单测）**

- 中文语境下 ASCII 标点转全角（`，。！？；：`），合并 `。。` / `!!!` 这类重复标点；
- 删除相邻重复词（「我们 我们」→「我们」），保留「看看」「谢谢」等合法叠词；
- 全角字母/数字转半角；小数点（`3.14`）不误转成句号；
- 中文与英文单词之间补空格（`我用 Python 写代码`），中文与数字之间不补（`我有3个苹果`）；
- 最终结果没有句末标点时补「。」（纯英文结果不强行加中文句号）；修正首尾空格与行首标点。

**状态机**

`SpeechSession` 只允许这些迁移，非法调用返回 `false` 且不改变状态：

```
Idle → Recording → Finalizing → Idle
Recording / Finalizing → Canceled   (Esc / 隐藏面板)
Recording / Finalizing → Error      (设备 / 权限 / 后端 / 模型)
Canceled / Error → Recording        (开始新一次会话)
```

**不阻塞 UI**：SAPI 在后台线程读取阻塞流并触发事件；Whisper 的模型加载与转写都在
`Task.Run` 中执行；采集、识别、后处理完成后通过 WPF `Dispatcher` 回到 UI 线程更新界面。
上屏仍走现有 `TextCommitService`，面板保持 `NOACTIVATE`，不会抢焦点。

---

## 8. 词库许可

中文数据来自 MIT 许可的开源项目，英文词表来自 SCOWL 宽松许可并以 google-10000-english
的词序排序。**没有**使用 GPL 的 rime-ice / rime-frost，也没有使用搜狗/百度词频、
《现代汉语常用词表》、Oxford/Collins 词表、商业英文词频或腾讯词向量。逐项说明见
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。

| 数据 | 来源 | 许可证 | 体积 / 数量 |
| --- | --- | --- | --- |
| 词表 + 词频 | fxsjy/jieba `dict.txt` | MIT | 348,436 条纯汉字词条 |
| 单字读音 | mozillazg/pinyin-data | MIT | 11,925 字，420 个音节 |
| 词组读音 | mozillazg/phrase-pinyin-data | MIT | 47,151 条 |
| 笔顺（主） | pwxcoo/chinese-xinhua | MIT | 7,045 字 |
| 笔顺（补） | theajack/cnchar-order 3.2.6 | MIT | 补齐至 7,298 字 |
| 英文词表 | en-wl/wordlist（SCOWL 2020.12.07） | 宽松许可（保留版权声明） | 59,641 词条 |
| 英文词频序 | first20hours/google-10000-english | 公有领域主张 + Google n-gram 条款 | 7,884 词命中排名 |
| 运行期数据 | 派生 | 见上 | 约 4.4 MiB（含 english 214 KiB gzip） |

**裁剪 / 压缩规则与影响**

1. jieba 词条仅保留纯汉字（含「〇」）、长度 1–8：349,046 → 348,436；丢弃含拉丁字母、数字、标点或超长词条。
2. 拼音变体：1 字全部读音、2 字 ≤4 种、3 字 ≤2 种、4 字以上取首读音，最终 408,161 条。
   极少数未收录词组的多音字可能只命中首读音。
3. `lexicon.txt.gz` 由约 9.4 MiB 明文压缩到 3.5 MiB；`stroke/entries.txt.gz` 0.42 MiB；
   运行期用 `GZipStream` 解压，不落临时文件。
4. 笔顺以新华字典「笔顺编号」为主，cnchar 补齐；52 个冲突字以新华为准。

更新数据：

```bash
python3 tools/fetch-data.py          # 下载 + 生成
python3 tools/fetch-data.py --offline  # 只用 tools/.cache
```

```powershell
pwsh tools/fetch-data.ps1            # Windows：下载后调用 Python 生成
```

许可证原文保存在 `src/HandwritingIme.Core/Data/licenses/`，`Data/sources.json` 记录上游 URL、
SHA-256 与生成数量；再分发时请一并保留。

---

## 9. 关键实现说明

### 9.1 不抢焦点（上屏目标正确的前提）

- 手写板窗口在 `SourceInitialized` 时追加 `WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW`；
- `ShowActivated="False"`，用 `Show()` 而不是 `Activate()`；
- 挂 `WndProc` 拦截 `WM_MOUSEACTIVATE` 返回 `MA_NOACTIVATE`，点击面板不会激活窗口；
- 置顶用 `SetWindowPos(HWND_TOPMOST, …, SWP_NOACTIVATE)`；
- 呼出时先 `GetForegroundWindow()` 记录目标，再显示面板。

因为面板永远不激活，键盘焦点留在原程序；面板需要的数字键/空格/Esc 通过
`WH_KEYBOARD_LL` 低级键盘钩子（仅面板可见时安装）截获，其余按键照常传给目标窗口。

### 9.2 识别后端可插拔

```csharp
public interface IRecognizer
{
    string Name { get; }
    Task<RecognizerAvailability> CheckAvailabilityAsync(CancellationToken cancellationToken = default);
    Task<RecognitionResult> RecognizeAsync(RecognitionRequest request, CancellationToken cancellationToken = default);
}
```

- `WindowsInkRecognizer`：`InkRecognizerContainer` + `InkStrokeBuilder` + `InkStrokeContainer`，
  把 Core 的笔迹模型逐点转成 `Windows.UI.Input.Inking.InkPoint`（携带压感），
  用 `RecognizeAsync(container, InkRecognitionTarget.All)` 识别；多行结果用 `CandidateComposer` 组合。
  这里刻意**没有**使用已失效的 Tablet PC SDK `Microsoft.Ink.InkCollector`。
- `OnnxRecognizer`：占位实现，注释里写明模型输入、预处理（`StrokeProcessor.Resample`）、
  `Microsoft.ML.OnnxRuntime` 推理、词表映射、连续模式切字等接入点。

### 9.3 委员会式候选合并

`CandidateRanker.Merge` 支持多来源候选：越靠前的来源权重越高（`1/(1+0.3*i)`），
同一文本重复出现有少量加成，按分数 → 首次出现顺序 → 文本字典序稳定排序，并写入 `Rank` 供数字键提示。
`CandidateComposer` 负责多行文本的笛卡尔组合（限制分支数，避免组合爆炸）。

### 9.4 高 DPI 与多显示器

- 清单声明 PerMonitorV2；
- 定位时用 `GetCursorPos` + `MonitorFromPoint` + `GetMonitorInfo`（物理像素）+
  `GetDpiForMonitor` 换算为 DIP，再交给 `PadPlacement` 做"右侧/下方优先，放不下翻转，最后夹进工作区"；
- 支持负坐标副屏；面板大于工作区时贴左上角。

---

### 9.5 语音链路

```
麦克风 → WasapiCapture（设备混音格式）
       → MediaFoundationResampler → 16 kHz / 单声道 / 16 bit PCM（20 ms 分块）
       → ISpeechRecognizer.PushAudio
          ├─ WindowsSpeechRecognizer：阻塞内存流 → SpeechRecognitionEngine（zh-CN，DictationGrammar）
          └─ WhisperSpeechRecognizer：内存 PCM → 内存 WAV → Whisper.net（zh，带中文 prompt）
       → SpeechPostProcessor（标点/重复词/数字英文/首尾空格）
       → SpeechInputController（SpeechSession 状态机 + Dispatcher marshal）
       → PadViewModel → TextCommitService.CommitAsync（与手写/拼音/英文同一条上屏管线）
```

- 采集与重采样都在 NAudio 中完成；若设备原生就是 16 kHz / 单声道 / 16 bit，则跳过重采样。
- 静音检测用每块 PCM 的 RMS：低于 0.012 持续 1.6 秒即自动结束（开始 0.8 秒后才启用，避免开头误判）。
- 最长录音时长由设置注入，默认 60 秒，范围 10~300 秒。
- 语音结果与键盘/手写共用 `Candidates` 与 `TextCommitService`，没有第二条上屏路径。

---

## 10. 已知限制

1. **管理员权限窗口无法注入**：本程序以 `asInvoker` 运行，目标是管理员窗口时 `SendInput` 会被 UIPI 拦截，
   剪贴板 + `Ctrl+V` 同样会被拦截。自动模式下会尝试剪贴板并在状态栏说明；彻底解决需要以管理员身份运行本程序
   （但那样又会反过来无法向普通窗口注入，取舍见验收清单）。
2. **WinRT 手写识别无法定制词表**：`InkRecognizerContainer` 只提供系统语言包内置的识别能力，
   不能加自定义词表/热词/专业词。需要定制词表时应接入 `OnnxRecognizer`（当前为占位）。
3. **Windows Ink 识别粒度**：连续模式依赖系统按行识别，字间距过小或过大可能被合并/拆错；
   单字模式会把候选截断为首个字素（整块面板视为一个字）。
4. **数字键/空格/Enter 的截获**：面板可见时，只有**确实能生效**的按键才会被消费 ——
   `1`~`9`（当前有候选且该位有候选）、空格（有候选或正在组词）、Enter（编码模式且有编码）、
   退格（编码模式且有编码）、Esc、多页时的翻页键。其余按键（包括字母）一律放行给目标窗口。
5. **DPI 切换的瞬时误差**：面板从高 DPI 显示器呼出到另一块不同缩放的显示器时，首次定位可能偏一点，
   再次呼出即正确（WPF 窗口 DPI 在移动后更新）。
6. **触摸/笔手感**：压感粗细只是视觉调制，识别仍使用点坐标与压感数值；不同 digitizer 的压感量程差异较大。
7. **拼音排序没有神经语言模型**：只使用 jieba 词频 + 简单长度/完全匹配/用户词频加权，
   极少数歧义句（如 `nh` 的多个同频词）排序可能与商业输入法不同。
8. **多音字覆盖有限**：词组读音来自 phrase-pinyin-data；未收录的词组按词长限制变体，
   极少数专有名词可能只命中首读音。
9. **笔画数据覆盖**：7,298 字（按 jieba 词频加权约 99.6%），生僻异体字可能查不到；
   词组编码由 30,000 个常用词生成。
10. **物理键盘不再默认参与拼音组词**：默认「按需拦截」模式下字母一律放行（这是修复“键盘被占用”的前提），
    用物理键盘打拼音需要在设置里把键盘挂钩改为「同时接管字母」，或直接用面板上的虚拟键盘。
    该模式会吞掉字母，属于高级选项，仍需实机确认与目标窗口 IME 的交互。
11. **开机自启未内置**：可自行把 exe 快捷方式放入 `shell:startup`。
12. **未做代码签名**：SmartScreen 可能提示"未知发布者"。
13. **语音输入未在 Linux 实机验证**：Linux 无法录音、也无法运行 WPF；本工程只在 Linux 完成编译与 Core 单测，
    麦克风电平、SAPI 中文识别器、实时文字延迟等必须按验收清单在 Windows 上验证。
14. **SAPI 依赖系统语音包**：未安装中文语音包时无法识别；即使安装，不同 Windows 版本的识别质量差异较大。
    程序只选择 `InstalledRecognizers()` 中的 zh-CN 识别器，不做静默降级。
15. **Whisper 非流式**：录音结束后才转写，CPU 上 `small` 模型通常需要 0.5~5 秒；没有部分结果。
    模型文件较大且不入库，需要用户自行下载（`tools/fetch-whisper-model.ps1`）。
16. **Whisper 原生库体积**：`Whisper.net.Runtime` 会把 whisper.cpp 原生库带进发布包，
    自包含单文件体积从约 163 MiB 增加到约 172 MiB。
17. **语音后处理是规则式**：只做标点、重复词、数字/英文夹带和首尾空格整理，
    不做语义级断句，也不会改写口误；极复杂的口语仍建议人工检查候选。
18. **录音与键盘钩子共存**：录音期间面板仍保持无焦点，`Esc` 由低级键盘钩子截获用于取消；
    如果目标程序也占用 `Esc`，需要在验收清单中确认实际表现。

---

## 11. 实际编译 / 测试结果（Linux 构建机）

> 构建环境：Debian GNU/Linux 13（x86_64 容器），.NET SDK 8.0.404，无 Windows 运行时。

| 步骤 | 命令 | 结果 |
| --- | --- | --- |
| 解决方案编译 | `dotnet build HandwritingIme.sln -c Release` | ✅ 成功，0 警告 0 错误 |
| 单元测试 | `dotnet test src/HandwritingIme.Tests/… -c Release` | ✅ **431 个测试全部通过**（428 + 3：参考图键宽比例 / 退格与回车所在行 / 手写板右侧功能栏尺寸 / 笔画键宽度；另有旧断言按新布局同步更新） |
| 单文件发布 | `dotnet publish … -r win-x64 --self-contained true -p:PublishSingleFile=true` | ✅ 生成 `HandwritingIme.exe`（约 172 MiB，含 Whisper.net 原生库） |
| 框架依赖发布 | `dotnet publish … -r win-x64 --self-contained false -p:PublishSingleFile=true` | ✅ 输出到 `release/win-x64-fd/`，按 3.8 MiB 切片 |

本次交付的切片（`release/win-x64-fd/`，共 10 片，合并后 36,139,307 字节 = 34.5 MiB，SHA-256
`bf5197f7b593a572db3b700548eee79f682ed5311d3970207a3e6a31936ae4b7`）：

```bash
# Linux / macOS / Git Bash
cat HandwritingIme.exe.part* > HandwritingIme.exe

# Windows cmd
copy /b HandwritingIme.exe.part* HandwritingIme.exe
```

目标机需要安装 [.NET Framework 4.8](https://dotnet.microsoft.com/download/dotnet-framework/net48)；
安装包会在检测失败时给出下载地址。

识别提速的 Core 层实测（模拟 12 笔 × 200 点，200 次识别取平均，Debian 13 / .NET 8）：

| 场景 | 每次识别耗时 | 说明 |
| --- | --- | --- |
| 旧：每次重建全部笔画 | 0.082 ms | 仅平台无关的“点校验 + 复制进新列表”部分 |
| 新：增量追加最后一笔 | 0.017 ms | 约 **4.9×** 提速 |
| 采样点数量 | 2400 → 1752（-27%） | 抽稀阈值 0.7 → 1.5 DIP |

> ⚠️ 上表只统计纯托管部分。真正的大头是 Tablet PC 的
> `RecognizerContext.Recognize`（COM 调用），只能在 Windows 上测；开启设置里的
> 「记录识别耗时」后，`error.log` 会给出实机 `[recognize] … elapsed=…ms`。
> `Ink` / `RecognizerContext` 是 STA COM 对象，识别全程留在 UI 线程，不跨 await 边界。

本机产物位置（`Directory.Build.props` 分流后）：中间目录 `artifacts/linux/obj/<工程名>/`，
程序集 `artifacts/linux/bin/<工程名>/Release/…`；Windows 上对应 `artifacts\win\…`。

说明：net48 构建通过 NuGet 包 `Microsoft.NETFramework.ReferenceAssemblies.net48` 提供引用程序集；
Tablet PC PIA 取自系统 GAC 的 `Microsoft.Ink.dll` 并随程序一起发布。

**未经实机验证**：所有 Windows 运行时行为（窗口焦点保持、热键注册、低级键盘钩子、SendInput 注入、
Windows Ink 识别、托盘图标、高 DPI 表现、麦克风采集与语音识别）都必须在 Windows 10/11 上按
[docs/ACCEPTANCE-CHECKLIST.md](docs/ACCEPTANCE-CHECKLIST.md) 逐项验证。新增的拼音/笔画/英文
交互（模式按钮、编码行、符号面板、翻页键）与语音输入（麦克风权限、SAPI 中文识别器、录音电平、
实时文字延迟、与键盘钩子共存）同样需要实机确认。

语音输入必须 Windows 实机验证的点：

1. **麦克风权限**：首次录音是否弹权限、拒绝后是否显示 `设置 → 隐私和安全性 → 麦克风` 引导；
2. **SAPI 中文识别器是否存在**：未装中文语音包时必须显示安装引导，装好后 `InstalledRecognizers()`
   能选中 zh-CN，且识别结果不是英文；
3. **录音电平**：波形柱高是否随音量变化，静音 1.6 秒是否能自动结束，噪声环境下是否误结束；
4. **实时文字延迟**：SAPI 部分结果从开口到出字的延迟，以及 Whisper `small` 从停止到出结果的耗时；
5. **与键盘钩子共存**：录音期间普通按键仍进入目标窗口，只有 `Esc` 被面板截获用于取消。

---

## 12. 按模式分区布局 + 虚拟键盘（触屏）

![手写模式：只有画布与候选条](preview/手写模式.png)

布局由 `PadLayoutPlanner`（Core）统一规划，视图把行高与窗口高度都绑定到 `PadViewModel.Layout`，
不再用 `Auto` 行叠高度，因此“算出来的高度”和“真实渲染”一致，切换模式后不会残留透明区。

| 模式 | 可见区域 | 键盘 | 窗口高度（560 宽窗口 / 538 面板） |
| --- | --- | --- | --- |
| 手写 | 模式条 + 候选条 + 画布（含右侧功能栏） + 工具栏 | 无 | **474**（52+54+300+46+22） |
| 拼音 / 英文 / 笔画 | 模式条 + 编码行 + 候选条 + 键盘 + 工具栏 | 26 键 / 9 键 / 五笔画 | **534**（键盘 314） |
| 数字 / 标点 | 同上（编码行保留，显示提示文案） | 3×4 数字 / 6×5 标点 | **534**（与上面完全同高，随宽度自适应） |

> 模式条从 38 加到 52 DIP：参考图的顶部工具栏是“图标在上、文字在下”的页签，
> 38 DIP 塞不下两行。五面同高的不变量不变，只是公共项一起 +14。

### 12.1 统一键盘规格（按参考图重排）

五个键盘面共用同一套规格，**同一档位下无论切到哪一面，键盘面板与窗口总高都不变**：

| 项 | 取值 | 说明 |
| --- | --- | --- |
| 行数 | **按参考图各面自定** | 26 键 / 数字 / 笔画 4 行；9 键 / 标点 5 行；行数不同则窗口高度不同 |
| 键高 | **自适应**：`(面板宽 / 10 − 间距) × 档位缩放`，夹在 **40..76 DIP** | 面板宽 = 窗口宽 − 22（外框）；上限 76 防止超大屏出现巨键 |
| 行间距 / 外边距 | 各自 = `round(面板宽 / 10 × 0.1)`，间距夹 4..9、边距夹 4..8 | 与键高同源，窗口放大时留白同比变宽 |
| 键帽圆角 | 4 DIP（底板 8 DIP） | 参考图是方角浅灰键帽 + 底部 1.5 DIP 投影带 |
| 键宽比例 | 标准键 1.0；Shift / 退格 / 回车 / 中英 / 符号 / `，.!12` 1.5；空格 2.0；笔画键 2.4 | 由参考图 800 DIP 键盘实测换算，键宽按各面权重分 |
| 四档尺寸 | 自适应键高的缩放基准 0.9 / 1.0 / 1.1 / 1.22（A- / A+ 手动微调） | 不再是固定像素，也不存在第二套几何 |
| 字号层级 | 主标签 = `键高 × 0.33`（夹 13..26），功能键 ×0.8，副标签 ×0.62 | T9 的 `abc`、笔画的「横竖撇点折」都用副标签层 |

键盘面板高度 = `5 × 键高 + 4 × 行距 + 2 × 边距`，再加 40 DIP 抬头行；窗口高度随宽度自适应：

| 窗口宽 | 面板宽 | 间距/边距 | 键高 | 键盘面板 | 键盘整块 | 编码类窗口总高 |
| --- | --- | --- | --- | --- | --- | --- |
| 480 | 458 | 5 / 5 | 40.8 | 234 | 274 | 494 |
| 560 | 538 | 5 / 5 | 48.8 | 274 | 314 | 534 |
| 640 | 618 | 6 / 6 | 55.8 | 315 | 355 | 575 |
| 720 | 698 | 7 / 7 | 62.8 | 356 | 396 | 616 |
| 800 | 778 | 8 / 8 | 69.8 | 397 | 437 | 657 |
| ≥ 900 | ≥ 878 | 9 / 8 | 76（封顶） | 432 | 472 | 692 |

同一宽度下四档微调（560 窗口）：小 43.9 / 中 48.8 / 大 53.7 / 特大 59.5 DIP → 总高 509.5 / 534 / 558.5 / 587.5。

### 12.2 各键盘面内容（按参考图分区）

| 键盘面 | 内容 |
| --- | --- |
| 26 键（拼音 / 英文） | **4 行、无数字行**（数字独立成页）：QWERTY 一行；A 行右移 1/2 键宽、行尾留 1/2 键宽空档；Z 行左端 `Shift`（参考图「分词」位）+ `z`~`m` + 右端 1.5 键宽退格；底行 `符号 中·英 ， 空格 。 ，.!12 回车` |
| 9 键（T9 拼音） | 按参考图的五列分区：最左窄标点列 `，。！？` + `符号`（1 键宽），中间三列宽字母键 `2 abc`~`9 wxyz`（2.4 键宽），最右功能列 `⌫ / ⏎ / ： / 26键 / ）`（1.8 键宽）；`0 空格`在第 4 行中间。5×5 = 25 键满格 |
| 五笔画 | **4 行 × 6 列**：最左竖排标点小格 `，。！？`（跨 3 行）；`一 / 丨 / 丿`、`丶 / フ / ＊通配`、`组词 / ： / ；`；中间空档把功能列推到最右；底行 `符号 中·英 空格 ，.!12 回车` |
| 数字 | **4 行**：3 列数字 + 空档 + 1 列功能键；`⌫` 在第 1 行右列，**回车跨第 2~3 行**；底行只有 `空格 0 .`（右列第 4 行留空） |
| 标点 / 符号 | 中文标点 / 英文标点 / 常用符号三页，每页 4×6 符号 + 一行 6 个功能键（`◀ ▶ 空格 ⌫ 返回 123`），凑满 6×5 网格 |

- **行数**：26 键 / 数字 / 笔画 / 标点 4 行，9 键 5 行；行数不同，窗口高度随之不同（不再强制五面同高）。
- **26 键 ⇄ 9 键**：入口从键位移到键盘抬头行（拼音模式显示 `9键` / `26键` 按钮）。
  参考图的键位里没有这个开关，而底行必须留给参考图的 7 个键；抬头行本来就有 A- / A+，语义一致。
- **手写画布右侧功能栏**：参考图是“画布 + 右侧两列四行功能键”。这里按 `PadLayoutPlanner.CanvasSidePadWidth`
  （152 DIP，四行与画布 300 等高均分）排了 `键盘 / 撤销 / 语音 / 清空 / 英文 / 识别 / 设置 / 隐藏` 八个按钮，
  全部复用现有命令；左下角是参考图的 `单字 / 连写` 胶囊标签。它们不是第二套键盘：没有键位网格与编码语义，
  只是工具栏按钮换了个位置，键帽样式复用同一套主题资源。
- **自适应尺寸**：窗口右下的拖拽柄改宽度，键宽按 `可用宽度 / 每行权重` 重分、键高 = `(面板宽/10 − 间距) × 档位缩放`
  并夹在 40..76 DIP；宽度夹在 480..980，单键不足 40 时改为横向滚动。视图与窗口高度规划共用
  `VirtualKeyboardLayouts.Measure()` 这一条计算路径，四档只作为缩放基准（A- / A+ 手动微调）。
- **顶部页签**：齿轮（设置）/ 手写 · 拼音 · 笔画 · 英文（图标 + 文字、选中态白底 + 蓝色下划线）/ 关闭，
  整条仍可拖动；`设置` 是新增入口（原来只在托盘与悬浮球里）。

![拼音 26 键（560 宽）](preview/拼音-26键.png)

![拼音 26 键（800 宽，键宽键高自适应放大）](preview/拼音-26键-800宽.png)

![拼音 9 键（800 宽，五列分区）](preview/拼音-9键-800宽.png)

![拼音 9 键](preview/拼音-9键.png)

![五笔画键盘（标点补满）](preview/笔画键盘.png)

![数字键盘](preview/数字键盘.png)

![标点面板](preview/标点面板.png)

![小尺寸档（40 DIP）](preview/小尺寸键盘.png)

![大尺寸档（54 DIP）](preview/大尺寸键盘.png)

![英文键盘](preview/英文键盘.png)

![设置窗口（左侧分组导航 + 每项一行 + 底部操作条）](preview/设置窗口.png)

### 12.3 与「多文输入法」参考图的对齐说明

| 参考图特征 | 处理 |
| --- | --- |
| 顶部工具栏：齿轮 / 图标+文字页签 / 关闭，选中页签白底 + 蓝色下划线 | ✅ 采纳（模式条 52 DIP，齿轮为新增设置入口） |
| 键帽浅灰渐变、1px 描边、4 DIP 圆角、底部 1.5 DIP 投影带 | ✅ 采纳（`KeyBackground / KeyShadowBrush` 主题资源，不用 DropShadow 以保触屏响应） |
| 键盘底板顶浅底深的中性灰渐变 + 8 DIP 圆角 | ✅ 采纳（`KeyboardBackdropBrush`） |
| 26 键：A 行右移 1/2 键宽、Z 行左功能键 + 右 1.5 键宽退格、底行 7 键（空格 2 键宽） | ✅ 采纳（权重 15/10/20） |
| 退格 / 回车用线框图标而不是文字 | ✅ 采纳（`BackspaceIconGeometry` / `EnterIconGeometry`） |
| 数字面板：3 列数字 + 1 列功能键、底行 空格 · 0 · . | ✅ 采纳（4 列等宽，功能列独立成组） |
| 手写板：画布 + 右侧两列四行功能键 + 左下角「单字」胶囊 + 十字/对角辅助线 | ✅ 采纳（功能栏尺寸由 `PadLayoutPlanner` 统一给，命令复用现有 `撤销 / 清空 / 识别 / 键盘 / 英文 / 语音 / 设置 / 隐藏`） |
| 数字行放在独立「数字」页签，26 键面没有数字行 | ❌ 未照搬：统一规格要求五面都 5 行，数字行留作第一行（否则 26 键面只有 4 行，切面变高） |
| 空格与回车跨行加高（数字面板的 2 行高回车） | ❌ 未照搬：单行等高的键位网格是“五面同高 + 四档尺寸”的实现基础，跨行键会引入第二套几何 |
| 笔画面：左侧竖排堆叠标点、右侧 `⌫/重输/?/⏎` 功能列 | ⚠️ 部分采纳：保留五笔画键与标点补满的分区，但标点仍是整键（堆叠小格需要另一种渲染单元）；`重输`（重置编码）没有对应语义，未新增 |
| 分词 / 重写 / `，。` 组合键、符号面板入口 | ⚠️ 部分采纳：`Shift` 占据分词位；`，.!12` 组合键直达数字面板；手写板用「清空」对应重写；未新增无后端语义的按键 |
| 候选条 | — 参考图未出现候选条（应为分离窗口），沿用现版候选条：卡片用同一套描边/圆角，序号改圆形徽标，首候选蓝底 |
| 设置窗口：左侧树状分组 + 右侧标题/说明 + 每项一行的“标签 + 控件” + 底部按钮行 | ✅ 采纳组织方式，分成 基础 / 键盘 / 手写识别 / 英文输入 / 语音输入 / 上屏与交互 / 外观与模糊音 七组，设置项一项不增不减，只重排与改名 |
| 设置窗口的 Win32 原生控件外观（灰底、3D 边框） | ❌ 未照搬：沿用本工程主题（浅灰面板、4 圆角、1px 描边），与键帽同一套皮肤 |
| 皮肤 / 背景图 / 透明度等设置项 | ❌ 不涉及：本工程主题只有浅色 / 深色两套字典，未引入 css 皮肤引擎 |

> 仍需 Windows 实机确认：页签图标字形（⚙ / ✕ 依赖系统字体）、键帽渐变在 100%/150%/200% DPI 下的观感、
> 长按退格在触屏上的重复速率、手写板右侧功能栏 152 DIP 在 480 宽面板下是否显得拥挤。

- **标点上屏**：所有标点键都是 `KeyboardKeyAction.Text` + `Ascii` 两个字段，中文模式走全角 `Text`，
  英文模式走半角 `Ascii`（`,` `.` `?` `!` `;` `:` `"` `'` `(` `)` `<` `>` `-` `...`），
  统一交给 `CommitPunctuationKey` → 既有 `CommitSymbol` / `CommitEnglishPunctuationAsync` 管线。
- **状态记忆**：`KeyboardExpandedInPinyin / InStroke / InEnglish`、`PinyinKeyboardLayout`、`KeyboardKeySize`
  都写进 `settings.json`；切换模式时各自恢复上次的键盘面与展开状态，手写模式永远不带键盘。
  键盘尺寸是全局单值：既然规格统一，只有全局同一档位才能保证“各面同高”，分模式存反而会让对照失效。
- **命中区**：40 / 46 / 54 / 62 DIP 四档（`KeyboardKeySize`），`Small` 固定 40，不允许更小。
- **界面直接调整**：键盘抬头行的 `A-` / `A+` 两枚按钮逐档缩放，立即写回 `settings.json` 并重算窗口高度
  （工具栏的「键盘 / 收起键盘」按钮只负责展开与折叠，避免两处入口语义混淆）。
  没有做“拖键盘顶边改高度”——手写板是 `AllowsTransparency + WindowStyle=None + WS_EX_NOACTIVATE` 的透明窗口，
  无边框拖拽命中区只能靠自绘热区，容易与 `KeepOnScreen` 抖动，且无法表达 4 档对齐；按钮方案确定、可测、可记忆。
- **超宽不压缩**：按键 `MinWidth = MinHeight = 键高`，键盘放在 `ScrollViewer(HorizontalScrollBarVisibility=Auto)` 里，
  面板窄于键盘需要宽度时横向滚动，不会把按键压到 40 DIP 以下。
- **视觉反馈**：按下时 `Background → AccentBrush`、前景变白；退格用 `RepeatButton`
  （Delay 350ms / Interval 55ms）实现长按连续删除。
- **不抢焦点**：所有按键与模式按钮 `Focusable=False`、`IsTabStop=False`，窗口 `WS_EX_NOACTIVATE`，
  点击只改布局不改前台窗口。
- **管线复用**：按键只产生语义，`PadViewModel.HandleKeyboardKey` 分发给既有编码 / 候选 / 上屏；
  五笔画键的虚拟键码就是 `1..5`、通配是 `0`，与物理键盘完全同一条编码路径。
- **尺寸变化**：窗口 `SizeChanged` 后把手写板拉回当前显示器工作区，切到更矮的模式也不会悬空在屏幕外。
- **面板自由拖拽（合并自用户改动）**：模式条（`⋮⋮` 手柄）与工具栏空白处按住即可移动面板，
  3 物理像素内视为误触；手动移动过一次后，再次呼出不会自动跳回光标位置。
  拖拽用 `GetCursorPos` 的物理像素逐帧增量 ÷ 当前显示器 DPI，跨屏不会漂移。

## 13. 悬浮球

![悬浮球](preview/悬浮示意.png)

- **外观**：56×56 圆形、渐变蓝底 + 白色「手」字、`Opacity=0.92`、置顶、不显示在任务栏。
- **交互**：按住拖动（位移 < 4 DIP 视为单击）；单击打开 / 收起手写板；
  右键菜单：打开手写板 / 切换输入模式 / 设置 / 隐藏悬浮球。
- **吸边**：松手时用 `FloatingBallPlacement.Resolve` 先夹回当前显示器工作区，
  再判断四边距离，小于 24 DIP 就吸附并保留 6 DIP 间距。
- **多显示器 / 高 DPI**：吸附用当前显示器工作区（`GetWorkingAreaPixels` ÷ 缩放比）；
  持久化同时写入 DIP 与**物理像素**两套坐标，恢复时优先用物理像素换算，
  即使主副屏缩放比不同、坐标是负数也能还原；记录点完全在工作区外时回到主屏右侧居中。
- **不抢焦点**：同样使用 `WS_EX_NOACTIVATE` + `WM_MOUSEACTIVATE → MA_NOACTIVATE`，
  点击悬浮球不会让目标窗口失去焦点。
- **设置**：`ShowFloatingBall`（关闭后开机不显示，托盘菜单可重新打开）、
  `FloatingBallLeft/Top`、`FloatingBallPhysicalX/Y`、`FloatingBallEdge`。

## 14. 键盘钩子放行规则

> 修复前的问题：面板一显示就装了全局钩子，且按模式吞掉所有字母 / 数字 / 标点，
> 导致用户在目标窗口里根本打不了字。现在把「是否吞键」抽成纯函数 `KeyboardHookPolicy.Decide`：

| 按键 | 拦截条件 | 其余情况 |
| --- | --- | --- |
| `Esc` | 面板可见 | 放行 |
| `1`~`9` / `0` | 当前有候选，且该序号确实存在候选 | 放行 |
| `←/→`、`[` `]` | 候选多于一页 | 放行 |
| `,` `.` | 多页且翻页键设置为逗号句号 | 放行 |
| `Backspace` | 编码模式且 `HasCode` | 放行（手写模式永远放行） |
| `Space` | 有候选，或编码模式且正在组词 | 放行 |
| `Enter` | 编码模式且 `HasCode` | 放行 |
| 字母 `A-Z` | 仅 `CaptureLetters` 高级模式且编码模式 | 放行（默认） |
| `Ctrl/Alt/Win` 组合、Tab、Delete、PageUp… | 不拦截 | 放行 |

- 三个模式：`Minimal`（默认，按需拦截）、`CaptureLetters`（额外接管字母，物理键盘打拼音）、
  `Off`（完全关闭，不安装钩子）。
- **安装时机**：`KeyboardHookPolicy.ShouldInstall(mode, padVisible)` 为真才 `Start()`；
  隐藏面板立即 `Stop()`；设置变更即时生效。
- **回调约束**：钩子回调里只调用纯判断函数，返回 1 才吞键；业务处理（选号、翻页、清编码）
  通过 `Dispatcher.BeginInvoke` 异步回到 UI 线程，避免超过系统 `LowLevelHooksTimeout`
  被静默摘钩或卡住全系统输入。
- 单测覆盖：可见性、修饰键组合、字母放行、选号越界、单页 / 多页、逗号翻页开关、
  退格与空格的组词条件、未知按键放行。

## 15. 托盘图标

![托盘图标](preview/托盘图标.png)

- **根因**：之前把 `DrawingImage`（矢量）直接赋给 H.NotifyIcon 的 `IconSource`。
  该库只接受 `BitmapSource`，运行时会抛
  `ImageSource type: System.Windows.Media.DrawingImage is not supported`，
  表现为启动弹错 + 托盘空白。
- **修法**：新增 `Assets/app.ico`（16/24/32/48/64/256 六档，蓝底白笔画，浅色/深色任务栏都清晰），
  以 `EmbeddedResource` 打包（`LogicalName=HandwritingIme.Assets.app.ico`）；
  `TrayIconProvider.Load(32)` 用 `IconBitmapDecoder` 选不小于目标尺寸的最小帧，`Freeze()` 后交给
  H.NotifyIcon；资源缺失时才回退到 `RenderTargetBitmap` 矢量兜底（仍是 `BitmapSource`）。
- **验证**：`TrayIconProvider.HasEmbeddedIcon()` 可确认资源已打进程序集；
  预览图展示了 16px 在深 / 浅任务栏中的实际观感与各尺寸帧。

## 16. 圆角溢出修复

![圆角对照](preview/圆角对照.png)

- **根因**：`Border.CornerRadius` 只影响自身的背景 / 边框绘制，不会裁剪子元素；
  WPF 的 `ClipToBounds` 又只做矩形裁剪。内部的直角子元素（白色 `ScrollViewer` /
  `ItemsControl` / 画布背景）因此从圆角外侧露出，形成“灰色直角”。
- **修法**：新增附加属性 `controls:RoundedClip.Radius`，在 `SizeChanged` 时用
  `new RectangleGeometry(new Rect(0,0,ActualWidth,ActualHeight), r, r)` 生成圆形裁剪。
  外层 Border 保留圆角背景与阴影，内层 Border 负责裁剪（`Clip` 会连阴影一起裁掉，所以不能放在同一层）。
- **覆盖范围**：手写板外层、候选条、编码行、书写区、语音面板、设置窗口（改成自绘圆角窗口）、
  输入框与按钮（App.xaml 里统一的圆角模板）、虚拟键盘面板、悬浮球。

## 17. 自定义改动合并记录

> 背景：用户在「很早期」版本上做了 12 个文件修改 + 新增 `FloatingButtonWindow`，
> 直接 `git apply` 会大面积冲突。这里按「理解意图后在新版重新落地」处理，
> 结论是 **新版已有的能力不重复引入，用户更好的行为吸收进新版结构**。

### 17.1 逐文件决策

| 文件 | 用户的改动 | 合并结果 |
| --- | --- | --- |
| `build.ps1` | 给脚本加 UTF-8 BOM | **吸收**。PowerShell 5.1 对无 BOM 文件按 ANSI 解析，中文注释会乱码 |
| `Interop/NativeMethods.cs` | `GetCurrentProcessId`、`GetClassName` | **吸收**，供下面的窗口归属判断使用 |
| `Interop/WindowInterop.cs` | `IsOwnProcessWindow`、`IsShellWindow` | **吸收**，用于过滤“自己的窗口 / 任务栏”这类假目标 |
| `Services/TextCommitService.cs` | 250ms `DispatcherTimer` 持续记录前台窗口 | **吸收**。托盘 / 悬浮球打开面板时也能拿到上屏目标，不再一直“未记录”而被迫走剪贴板 |
| `App.xaml.cs` | `StartTracking` / `StopTracking`、钩子启动失败提示、常驻安装钩子、`FloatingButtonWindow` | **部分吸收**：跟踪器启停与启动失败提示吸收；**常驻安装钩子不吸收**（新版 `KeyboardHookPolicy` 要求面板隐藏即卸载、`Off` 模式不装钩子）；悬浮开关不吸收（见下） |
| `Services/TrayService.cs` | 由 `DrawingImage` 手搓 PNG-in-ICO 塞 `TaskbarIcon.Icon` | **保留新版**。新版已改为内嵌多尺寸 `app.ico` + `TrayIconProvider.Load` 返回 `BitmapSource`，比运行时渲染更清晰（16~256 六档帧） |
| `Views/FloatingButtonWindow.xaml(.cs)` | 新增 52×52 圆形“写”字悬浮开关 | **不吸收**。新版 `FloatingBallWindow` 已具备拖拽 / 吸边 / 右键菜单 / 多显示器恢复 / 物理坐标持久化，交互更完整；同时只保留一套悬浮窗 |
| `ViewModels/PadViewModel.cs` | 自带 `VirtualKey` 键表与 `PressVirtualKey`、`VirtualShift`、`PadHeight=420`、呼出保留上次模式、按键“无事可做就放行” | **部分吸收**：键表 / Shift 由新版 `VirtualKeyboardLayouts` + `HandleKeyboardKey` 取代；`PadHeight` 不再调（新版高度由 `PadLayoutPlanner` 按键盘行数算）；**吸收**“保留上次模式”与按键放行语义 |
| `Views/HandwritingPadWindow.xaml` | 去掉固定宽高绑定、加 `KeyButtonStyle`、编码区塞触摸键盘、模式条/工具栏拖拽手柄 | **部分吸收**：固定宽高绑定无需去（新版绑 `PadWidth` / `TotalHeight`，随布局变化）；键盘由 `VirtualKeyboard` 承载；**吸收**拖拽手柄与 `⋮⋮` 提示 |
| `Views/HandwritingPadWindow.xaml.cs` | 自由拖拽 + 手动移动后不再自动定位 | **吸收**，并与新版 `KeepOnScreen` 共存（尺寸变化仍会夹回工作区） |
| `Core/Services/InjectionPolicy.cs` | `IsTextInjectable` 从 `IsNullOrWhiteSpace` 改为 `IsNullOrEmpty` | **吸收**。空格 / 换行是合法文本，按空格就该上屏一个空格 |
| `Core/Models/AppSettings.cs` | `PadHeight` 默认 300 → 420 | **不吸收**。用户加高是为了塞下自绘键盘；新版编码类模式去掉画布、键盘单独占行（总高 494~692，随宽度自适应），画布保持 300 才不会让手写板过高 |
| `Tests/InjectionPolicyTests.cs` | 空白文本可注入 + 新增 `WhitespaceOnlyText_IsStillInjectable` | **吸收并扩展**：保留 `""`/`null` 为空，`" "`、`"\r\n\t"` 改为可注入（净增 1 个测试） |
| `Tests/AppSettingsTests.cs` | `PadHeight` 断言 300 → 420 | **不吸收**（同上，默认值维持 300） |

### 17.2 吸收后仍然保持的新版约束

- 模式分区布局：手写模式只有画布、无键盘；拼音 / 笔画 / 英文无画布。
- 统一键盘规格与标点补位（5 行、四档尺寸、各面同高）与 `A- / A+` 档位。
- T9 九键与 26 键切换、`KeyboardExpandedIn*` 记忆。
- 钩子放行策略：`Minimal` 默认按需拦截，面板隐藏立即卸载，`Off` 完全不装。
- 识别增量（`RecognitionStrokeSync`）与防抖（`RecognitionThrottle`）。

### 17.3 无法吸收 / 主动拒绝的改动

1. **常驻安装键盘钩子**：用户为了让钩子在词库加载前装好而常驻，代价是面板隐藏后仍全局挂钩。
   新版改成“失败可见”（`Start()` 返回 false 时状态栏 + 托盘提示），保留按需安装。
2. **第二套悬浮窗（FloatingButtonWindow）**：与 `FloatingBallWindow` 功能重叠且缺吸边 / 多显示器，
   按“不要同时保留两套悬浮窗”的要求放弃。
3. **`PadHeight` 默认 420**：新版布局已为键盘单独预留高度，改默认值只会让手写模式过高（580 DIP）。
4. **自绘虚拟键盘（`VirtualKey` / `PressVirtualKey`）**：新版键盘有长按退格、符号三页、T9 副标签、
   四档尺寸与横向滚动，用户版本只有固定宽度的三行键表，无法覆盖这些规格。
5. **手写模式 Enter 识别**：ViewModel 内已按“有笔迹才识别”落地；但钩子策略在手写模式仍放行 Enter
   （避免吞掉目标窗口的回车），所以实际识别请用「识别」按钮或先落笔。

### 17.4 合并后验证

| 项 | 结果 |
| --- | --- |
| `dotnet build HandwritingIme.sln` | ✅ 0 警告 0 错误 |
| `dotnet test`（Core） | ✅ 431 通过 / 0 失败 |
| 框架依赖发布 | ✅ `release/win-x64-fd/HandwritingIme.exe`，36,139,307 字节，SHA-256 `bf5197f7b593a572db3b700548eee79f682ed5311d3970207a3e6a31936ae4b7`，按 3.8 MiB 切片（part0~part9） |

> 拖拽、钩子安装失败提示、上屏目标跟踪等都属于 Windows 运行时行为，仍需按
> [docs/ACCEPTANCE-CHECKLIST.md](docs/ACCEPTANCE-CHECKLIST.md) 在 Windows 实机确认。
