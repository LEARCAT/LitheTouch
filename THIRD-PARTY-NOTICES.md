# 第三方数据与依赖声明

本工程的中文输入数据来自 **MIT 许可** 的开源项目，英文词表来自 **SCOWL 宽松许可**
并以 **google-10000-english 的词频排名**（公有领域主张）排序。没有使用任何 GPL 词库/数据
（明确排除 rime-ice、rime-frost 等 GPL 方案），也没有使用搜狗/百度词频、《现代汉语常用词表》、
Oxford/Collins 词表、商业英文词频或腾讯词向量。

运行期派生数据位于 `src/HandwritingIme.Core/Data/`，由 `tools/fetch-data.py`（或
`tools/fetch-data.ps1`）下载上游原始文件后生成。`Data/sources.json` 记录了上游 URL、
SHA-256 与生成数量，便于复现。

## 1. 数据来源

| 数据 | 上游项目 | 许可证 | 用途 | 是否修改 |
| --- | --- | --- | --- | --- |
| 词表 + 词频 | [fxsjy/jieba](https://github.com/fxsjy/jieba) `jieba/dict.txt` | MIT | 348,436 个纯汉字词条（原始 349,046，过滤后）及其词频 | 是：过滤非纯汉字/超长词条；补充拼音与多音字变体 |
| 单字读音 | [mozillazg/pinyin-data](https://github.com/mozillazg/pinyin-data) `pinyin.txt` | MIT | 11,925 个常用字的无声调读音，单字兜底 | 是：去声调、`ü→v`、过滤非法音节 |
| 词组读音 | [mozillazg/phrase-pinyin-data](https://github.com/mozillazg/phrase-pinyin-data) `pinyin.txt` | MIT | 47,151 条词组读音，用于多音字消歧 | 是：去声调、`ü→v` |
| 菜品词补充 | [thunlp/THUOCL](https://github.com/thunlp/THUOCL) `THUOCL_food.txt`（经 [billguocs/Rime](https://github.com/billguocs/Rime) `THUOCL_food.dict.yaml` 带拼音版） | MIT（官方声明可商用，学术使用请引用 THUOCL） | 约 4,700 个菜品/食品词条（宫保鸡丁、西湖醋鱼、灌汤包等），补常用菜名 | 是：按菜名特征过滤品牌/添加剂/食材，词频缩放后合并 |
| 笔顺（主） | [pwxcoo/chinese-xinhua](https://github.com/pwxcoo/chinese-xinhua) `data/word.json` | MIT | 7,045 个字的「笔顺编号」，转五笔画 | 是：抽取 1–5 数字编码 |
| 笔顺（补） | [theajack/cnchar](https://github.com/theajack/cnchar) `cnchar-order@3.2.6` | MIT | 补齐 6,939 个字，合并后 7,298 字 | 是：26 种笔画字母映射为五笔画 |
| 英文词表 | [en-wl/wordlist](https://github.com/en-wl/wordlist)（SCOWL 2020.12.07） | 宽松许可：任何目的可用，保留版权声明 | 59,641 个英文词条（含 61 个缩写、27 个连字符词） | 是：裁剪长度/字符集、过滤所有格、gzip |
| 英文词频序 | [first20hours/google-10000-english](https://github.com/first20hours/google-10000-english) | 仓库无 LICENSE；README 的公有领域主张 + Google n-gram 条款（任何用途可用，建议致谢） | 7,884 个词条的排名信号 | 是：只取词序，不复制语料 |

> 英文词频数据位于 `src/HandwritingIme.Core/Data/english/frequency.txt.gz`，由
> `tools/fetch-english-data.py` 生成；上游 SHA-256、最终文件 SHA-256、裁剪规则记录在
> `src/HandwritingIme.Core/Data/sources.json` 的 `english` 节点。生成物 214 KiB（gzip），
> 解压后约 989 KiB，远低于 2 MB 上限。
>
> - SCOWL tarball SHA-256：`5587667caa20c4891390c2d42dbb4d5c4c3f41bee77af1457ece3ba23fb859cc`
> - google-10000-english.txt SHA-256：`9c965d384526facc59260e94f8ccff1582633fa385004abe1455ed457062acbc`
> - 生成的 frequency.txt.gz SHA-256：`5cd693f86e339d57b263d879aa055d6791c1db4a56f8bcd444cba8aec1aeefe1`
>   （59,641 词条，219,543 字节）
>
> 许可核对要点：
> - **SCOWL**：`Copyright` 明确授予「use, copy, modify, distribute and sell … for any purpose」
>   的权利，只要求保留版权声明；其词表还包含 Moby Words II、UK English Wordlist 等
>   **public domain** 子来源。原文保存在 `Data/licenses/scowl-COPYRIGHT.txt`。
> - **google-10000-english**：仓库没有 LICENSE 文件，README 将其说明为 Google Web Trillion
>   Word Corpus 的 1 万高频词，并以公有领域/无限制使用的主张发布；Google 对 n-gram 数据的
>   条款为「any purpose 均可自由使用，致谢与链接会被感谢」。我们只使用它的**词序**作为
>   词频信号，词表本体来自 SCOWL。说明保存在
>   `Data/licenses/google-10000-english-NOTICE.txt`。
> - 明确**没有**引入 Oxford/Collins 词表、商业词频、wordfreq 的 CC-BY-SA 数据、SUBTLEX
>   或任何许可不明的词库。

许可证原文随数据保存在 `src/HandwritingIme.Core/Data/licenses/`。

### 为什么没有使用 hanzi-writer-data / Make Me a Hanzi

`hanzi-writer-data` / `Make Me a Hanzi` 的笔顺数据来自 Arphic Public License（弱 copyleft，
常与 LGPL 一起讨论）。本工程优先选择了许可更干净的 MIT 来源：

- 新华字典数据直接提供「笔顺编号」（横1竖2撇3点/捺4折5），覆盖 7,045 字；
- cnchar-order 提供 6,939 字的笔顺字母码，补齐新华字典缺失的常用字（如“不”“大”）；
- 两者合并后 7,298 字，按 jieba 词频加权覆盖率约 99.6%（未覆盖的主要是生僻异体字）。

如果以后需要更高覆盖，可再引入 Arphic/LGPL 数据，但必须在本文中单独标注弱 copyleft
并保留其许可证原文；当前版本**没有**引入。

## 2. 生成规则与影响

1. **词表裁剪**：仅保留纯汉字（含“〇”）、长度 1–8 的 jieba 词条，保留原词频。
   349,046 → 348,436 条；被丢弃的是含拉丁字母、数字、标点或超长的人名/术语。
2. **词组读音**：优先采用 phrase-pinyin-data；未覆盖的词按单字读音拼合。
   多音字变体上限：1 字全部读音、2 字最多 4 种、3 字最多 2 种、4 字以上取首读音。
   最终 408,161 条「词 + 读音」变体。影响：极少数未收录词组的多音字可能只命中首读音。
3. **压缩**：`pinyin/lexicon.txt.gz`（3.5 MiB，解压约 9.4 MiB）与
   `stroke/entries.txt.gz`（0.42 MiB）使用 gzip level 9，运行期用 `GZipStream` 解压；
   单字读音、音节频次、五笔画码表保留明文，便于审阅。
4. **笔顺合并**：以新华字典「笔顺编号」为主，cnchar-order 补齐；两者对同一字冲突 52 个，
   一律以新华字典为准。cnchar 的竖钩（g）按五笔画惯例归入“竖”，提（i）归“横”，
   其余折笔/钩/弯归“折”。
5. **词频用途**：只用于候选排序，不做语言模型训练；用户词频保存在本地 JSON，不上传。
6. **英文词表**：SCOWL 10/20/35/40/50 档与缩写文件取并集，仅保留小写 ASCII 字母、
   撇号、连字符，长度 1–24；撇号只保留常见缩写（丢弃 `ability's` 等所有格），连字符只
   补入人工挑选的 27 个高频固定拼写。词频命中 Google 前 1 万时取
   `10,000,000 - 100 × 排名`（查表键去掉撇号/连字符，`don't → dont`），否则按 SCOWL
   档位取 8M/6M/4M/2M/0.5M。用户实际上屏的英文词写入
   `%APPDATA%\HandwritingIme\user-english.json`，与 `user-pinyin.json` 同目录、分文件。

## 3. 运行期 NuGet 依赖

| 包 | 许可证 | 用途 |
| --- | --- | --- |
| CommunityToolkit.Mvvm | MIT | `ObservableObject` / `RelayCommand` |
| H.NotifyIcon.Wpf | MIT | 系统托盘图标 |
| NAudio | MIT | WASAPI 麦克风采集、`MediaFoundationResampler` 重采样到 16 kHz 单声道 16 bit |
| System.Speech | MIT | Windows 自带 SAPI 语音识别（`SpeechRecognitionEngine`，zh-CN） |
| Whisper.net / Whisper.net.Runtime | MIT | 本地 Whisper 推理托管封装；Runtime 包内是 MIT 的 whisper.cpp 原生库 |

除此之外没有新增依赖；拼音 Trie、DP 切分、笔画匹配、分页、语音后处理与状态机均为本工程自实现。

### 3.1 Whisper 模型许可

- 模型权重来自 **OpenAI Whisper**（MIT 许可），由 [ggerganov/whisper.cpp](https://github.com/ggerganov/whisper.cpp)
  转换为 ggml 格式；whisper.cpp 本身也是 MIT。
- 下载地址：`https://huggingface.co/ggerganov/whisper.cpp`（脚本 `tools/fetch-whisper-model.ps1`
  只下载 `ggml-*.bin`，不做任何修改）。
- **模型不入库、不打进发布包**：体积 75 MiB ~ 3.1 GiB，已在 `.gitignore` 中忽略 `models/` 与 `*.bin`。
- 再分发模型时请保留 OpenAI Whisper 与 whisper.cpp 的 MIT 版权声明；音频只在本机内存处理，
  不会发送给任何模型服务。

## 3.2 界面图标

- 键盘 / 工具栏 / 设置窗口的矢量图标来自 [Lucide](https://lucide.dev/)（ISC License），
  由 `tools/generate-lucide-icons.py` 抓取 SVG 路径并生成 `AppIcons.cs`。
- 图标统一按 24×24 viewBox、描边方式渲染，不引入新的 NuGet 运行时依赖。
- 符号目录由 `tools/generate-symbol-catalog.py` 从 https://www.lddgo.net/common/symbol 抓取生成，
  已排除「埃及象形文字」分类；原始字符本身不构成软件依赖。

## 3.3 表情符号字体

- 符号面板「表情符号」「交通工具」等分类使用的 emoji 字形来自 **Noto Emoji**
  （Google，SIL Open Font License 1.1），随程序打包为 WPF 资源字体
  `src/HandwritingIme.App/Assets/Fonts/NotoEmoji-Regular.ttf`，不改动字形；
  Win7 系统字体缺少这些码位时由它渲染，避免键帽显示成方块。
- 许可证原文随源码保存在 `src/HandwritingIme.App/Assets/Fonts/OFL.txt`，
  并作为资源打包进程序；再分发时请一并保留。

## 4. 合规提示

- 再分发本工程时，请同时保留 `Data/licenses/` 下的上游许可证原文和本文件。
- 派生数据（去声调、五笔画转换、gzip 压缩）不改变上游的 MIT 许可属性。
- 如果需要替换数据源，请运行 `tools/fetch-data.py` 重新生成，并同步更新本文件与
  `Data/sources.json`。
