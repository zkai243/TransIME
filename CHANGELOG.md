# Changelog / 更新日志

本项目遵循 [Semantic Versioning](https://semver.org/) 规范。完整安装包与便携版可在 [GitHub Releases](https://github.com/zkai243/TransIME/releases) 下载。

---

## [v1.0.13] - 2026-12-13

### ✨ 快捷键录制、新手引导与多语种支持 (Added & Improved)
- **快捷键直接按键录制**：「外观与快捷键」页升级为点击录制框直接按键盘组合录入（支持翻译快捷键与全局划词快捷键），即时冲突校验并生效，仍保留一键「恢复默认」。
- **首次启动 2 步欢迎引导**：「概览」页首次打开展示简洁的 2 步新手引导卡片，引导按 `Win + Space` 切输入法并在记事本体验 `Tab` 译文上屏与划词查词，点击「知道了」后不再打扰。
- **云端多语种目标翻译**：「翻译与引擎」页新增「目标翻译语言」选择器，支持英语、日语、韩语、法语、德语、西班牙语、俄语（使用 OpenAI 兼容大模型或 Azure 翻译生效；中↔英默认继续支持纯离线 NMT）。
- **轻量版下载取消 & 一键修复输入法注册**：支持中途取消离线模型下载并自动清理临时文件；「输入法」页新增「修复输入法注册」按钮；安装向导升级为中英双语提示；CI 新增 `DynamicResource` 主题键一致性校验。

---

## [v1.0.12] - 2026-12-13

### ✨ 界面精简与任务栏图标修复 (UI Cleanup & Taskbar Icon Fix)
- **移除用户用不到的开发调试项**：从「翻译与引擎」页移除「模拟服务」选项与「开发调试 · 模拟模式」卡片，三大真实翻译通道（本地离线 / OpenAI 兼容 / Azure）改为对称三栏卡片布局。
- **修复 Windows 任务栏图标未同步更新**：新增原生 Win32 `WM_SETICON`（`ICON_BIG` / `ICON_SMALL`）高清图标注入，绕过 Windows 资源管理器旧版图标缓存，任务栏与窗口标题栏实时显示全新图标。
- **中/英双语浅色演示动画**：同步更新 README 中文与英文版演示动画（`transime-demo.gif` / `transime-demo-en.gif`）。

---

## [v1.0.11] - 2026-12-13

### ✨ 轻量版发布 & 软件内一键按需下载离线模型 (Lite Edition)
- **新增 TransIME 轻量版（Lite）安装包与便携包**：不预装 ~115 MB 离线神经翻译模型，安装包体积大幅缩小，适合优先使用云端大模型或追求极致轻量的用户。
- **软件内「一键下载离线模型」**：在「翻译与引擎」页新增离线模型状态检测与一键按需下载按钮；下载并解压至当前用户目录 `%LocalAppData%\TransIME\nmt-models`（无需管理员权限），实时展示下载百分比与 MB 进度，完成后自动切至本地离线引擎并后台预热。
- **轻量版智能升级匹配**：软件内自动更新自动识别当前安装是完整版还是轻量版，优先匹配对应版本的安装程序进行无感升级。

---

## [v1.0.10] - 2026-12-13

### ✨ 交互打磨、架构重构与安装包瘦身 (UX Polish & Size Optimization)
- **修复侧边栏图标发糊**：重新按 `256 → 16` 顺序打包 `transime.ico`，侧边栏直接加载 512px 高清 PNG，高分屏下锐利清晰。
- **7 页清晰归类**：将控制台重组为「概览 / 输入法 / 翻译与引擎 / 划词翻译 / 外观与快捷键 / 历史与生词 / 运行日志」，消除混杂长页。
- **实时候选窗预览 & 现代托盘右键菜单**：「外观与快捷键」页新增所见即所得的实时候选条预览卡片；系统托盘右键菜单升级为自适应浅/深色的圆角高亮样式。
- **细节体验补齐**：全局输入框新增占位提示文字（Placeholder）；自定义快捷键支持一键「恢复默认」；更新提示横幅支持手动关闭。
- **无损安装包瘦身**：Inno Setup 升级为 `lzma2/ultra64` 极限固实压缩，原生 C++ DLL 开启 `-s` 符号裁剪，并清理便携 Python 与 CTranslate2 未用运行库/头文件，在不影响任何离线功能前提下进一步缩小安装包体积。

---

## [v1.0.9] - 2026-12-13

### ✨ 视觉统一、流式翻译与性能升级 (UI, Streaming & Performance)
- **全新应用图标 & 托盘动态图标**：重制 `transime-icon.svg`、`transime-icon-512.png` 与多分辨率 `transime.ico`（蓝色渐变圆角矩形 + 磨砂玻璃「文 / A」双卡片）；系统托盘模式指示图标同步升级为圆角语义色块（`中` / `EN` / `译` / `草` / `繁`）。
- **云端大模型 SSE 流式实时预览**：使用 OpenAI 兼容大模型（DeepSeek / 通义千问 / OpenAI / Gemini / Ollama）时自动启用 `stream: true`，译文逐词实时呈现在悬浮窗中（自动抑制未闭合 `<think>` 思考过程），非流式接口自动无缝回退。
- **输入法悬浮窗与主体界面完全统一**：悬浮候选窗与划词弹窗新增 85–95ms 顺滑淡入动画、流式生成浅蓝预览态与语义胶囊徽章；「跟随系统」主题新增 Windows `UserPreferenceChanged` 实时监听，系统切换深/浅色立即热刷新。
- **检查更新国内镜像兜底 & 离线 NMT 闲置内存回收**：GitHub API 超时或限流时自动回退至 `ghfast.top` 镜像拉取最新版本与更新日志；本地离线 NMT 连续闲置 15 分钟自动释放 Python worker 内存，下次使用无感恢复。

---

## [v1.0.8] - 2026-12-13

### ✨ 界面焕新与更新体验升级 (UI & Updater)
- **全新界面 UI 重塑**：全面重塑控制台主窗口、悬浮候选翻译窗与划词翻译弹窗，采用默认浅色主题，支持「浅色 / 深色 / 跟随系统」三态即时切换；保留原生 Windows 右上角窗口按钮并适配 Windows 11 原生圆角与标题栏配色。
- **现代侧边栏与分组卡片布局**：侧边栏采用彩色圆角图标徽章与蓝色选中胶囊，内容区改为分组圆角卡片、胶囊拨动开关与分段控制器；悬浮窗去除霓虹边框，改用细腻描边、柔和阴影与胶囊高亮候选词。
- **发现更新附带更新日志 & 自主选择**：检查到新版本时自动解析并展示 GitHub Release 更新日志，普通更新提供「立即更新 / 暂不更新 / 跳过此版本」供用户自由选择；若发布标记为重大 Bug 修复（如 `【重大修复】` / `[CRITICAL]`），则自动高亮并提醒用户立即更新。

---

## [v1.0.7] - 2026-12-12

### ✨ 新增功能与体验优化 (Added & Improved)
- **软件内更新支持国内镜像加速**：更新横幅新增「使用国内镜像加速下载更新（`ghfast.top`）」开关并持久化保存，国内无代理环境下也可在软件内高速完成更新包下载。
- **用户自造词库纳入一键备份/恢复**：`ExportBackup` / `ImportBackup` 自动打包并恢复 `%LocalAppData%\TransIME\rime-user\user_custom.dict.yaml`，换机或重装后可完整还原个人词库。
- **托盘菜单一键暂停/恢复划词快捷键**：系统托盘右键菜单新增「启用划词翻译快捷键」勾选开关，游戏、远程桌面或专业软件场景下可一键临时让出 `Ctrl+Shift+D`。

---

## [v1.0.6] - 2026-12-12

### ✨ 痛点修复与增强 (Added & Fixed)
- **以词定字（`[` / `]`）**：有中文候选词时按 `[` 直接上屏当前高亮词的首字、按 `]` 上屏尾字（支持草稿模式），并补充单元测试。
- **更新失败一键回退网页下载**：软件内下载更新包失败时自动展示「网页下载」兜底按钮，方便用户直接跳转浏览器下载。
- **离线 NMT 缺失运行库友好提示**：`LocalNmtTranslationProvider` 捕获 worker 退出码与 `stderr`，遇到 `0xC0000135` / `DLL load failed` / `vcruntime` 异常时明确提示安装微软 VC++ 2015–2022 x64 运行库或先切换云端 API。
- **安装包开机自启记忆**：Inno Setup `startup` 任务补充 `Flags: checkedonce`，默认勾选且在升级安装时保留用户原有选择。

---

## [v1.0.5] - 2026-12-12

### ✨ 软件内自动更新 (Added)
- **软件内流式下载与自动安装**：控制面板「检查更新」自动解析 GitHub Release 中的 `TransIME-Setup-*-win-x64.exe` 资产；点击「立即更新」可在软件内实时显示下载进度（百分比与 MB），校验文件大小及 PE `MZ` 文件头后自动以 `/SILENT` 启动安装程序并退出旧宿主进程。

---

## [v1.0.4] - 2026-12-12

### ✨ 习惯对齐与便捷工具 (Added & Improved)
- **可选逗号/句号（`,` / `.`）翻页**：新增 `EnableCommaPeriodPaging` 设置项与控制台开关，开启后在有中文候选词时按 `,` / `.` 即可上下翻页。
- **竖排模式 `←` / `→` 翻页**：竖排候选模式下按 `←` / `→` 直接切换上/下一页，`↑` / `↓` 移动高亮候选词。
- **托盘「竖排候选列表」开关 & 「打开数据/日志目录」按钮**：托盘右键新增横/竖排切换；「运行日志」页新增一键打开 `%LocalAppData%\TransIME` 目录按钮，并补充翻页单元测试。

---

## [v1.0.3] - 2026-12-12

### 🐛 关键修复 (Fixed)
- **修复所有候选词第二页为空的翻页 Bug**：在 `transime_pinyin.schema.yaml` 与 `transime_flypy.schema.yaml` 的 `processors` 中补全 `- key_binder`，并将 `RimeNativeInputEngine.PageNext()` / `PagePrev()` 改为直接发送 X11 翻页键码 `XK_Page_Down` (`0xff56`) / `XK_Page_Up` (`0xff55`)，彻底解决按 `=` / `+` / `PageDown` 翻页后候选栏变空的问题。

---

## [v1.0.2] - 2026-12-12

### 🐛 稳定性与细节修复 (Fixed)
- **精简 Shift 中/英模式切换提示**：将模式切换浮窗精简为紧凑单行胶囊（`英 [EN]` / `中 [中文]`），停留时间由 `1100ms` 缩短为 `700ms`，避免遮挡光标附近内容。
- **全局异常兜底与 CI 资源校验**：`App.xaml.cs` 注册 `DispatcherUnhandledException` / `AppDomain.CurrentDomain.UnhandledException` 写入 `host.log`；`ControlPanelWindow` 动态读取程序集版本号；优化 UI 日志框满 500 行后的批量裁剪性能；GitHub CI 新增 XAML `StaticResource` 键名自动校验。

---

## [v1.0.1] - 2026-12-12

### 🐛 启动崩溃修复 (Fixed)
- **修复部分 Windows 10/11 环境启动即闪退（`XamlParseException`）**：修正 `ControlPanelWindow.xaml` 中缺失的 `PrimaryBtn` / `GhostBtn` 资源键名为 `PrimaryButton` / `SecondaryButton`。

---

## [v1.0.0] - 2026-12-10

> 🎉 **TransIME 1.0.0 正式里程碑版本**：经过全面全链路审计、安全加固与 36 项自动化验收测试，正式达到日常主力输入法与全局划词工具生产就绪标准。

### 🐛 1.0 发版前全面审计修复 (Fixed)
- **修复启动时禁用划词快捷键后再开启不生效 & 剪贴板浮窗 `Esc` 无法关闭**：`App.xaml.cs` 无条件订阅 `HotkeyPressed` 事件，且 `GlobalHotkeyManager.SetPopupHotkeysActive` 自动按需初始化隐藏消息窗口，确保禁用全局划词快捷键时托盘「翻译剪贴板」浮窗仍可按 `Esc` 关闭，且随时重新启用快捷键立即生效。
- **修复术语表目标含 `$` 符号被正则误解析**：`GlossaryHelper.RestoreTerms` 改用 `MatchEvaluator` 字面量替换，避免 `$100`、`$HOME`、`$$` 等术语内容被 `.NET` 正则替换为反向引用。
- **修复云端接口返回非 JSON 内容（如代理/认证页 HTML）未捕获异常**：`OpenAiCompatibleTranslationProvider` 与 `AzureTranslatorProvider` 均捕获 `JsonException` 返回清晰错误并支持自动降级离线 NMT；同时为 Azure HTTP 429 补全 `Retry-After` 响应头支持。
- **修复程序员变量命名缩写边界拆分**：`CodeNamingFormatter` 新增连续大写缩写边界拆分（如 `HTTPRequest` → `httpRequest` / `http_request` / `HTTP_REQUEST`、`XMLParser` → `xml_parser`）。
- **DPAPI 密钥内存清零与原子写入 & 安装包升级/卸载加固**：`DpapiSecretStore` 释放非托管明文缓冲区前逐字节清零并以 `.tmp` + `File.Move` 原子保存；Inno Setup 升级 `taskkill` 后增加 300ms 释放文件锁缓冲，卸载时彻底清理 `HKCU\...\Run\TransIME` 自启项。

### 📦 1.0.0 工程与元数据完善 (Release Polish)
- **原生版本资源对齐**：为 `TransImeTsf.dll` 补全标准 Win32 `VS_VERSION_INFO`（`1.0.0.0`），为 `TransIme.Host` 与 `TransIme.Core` 写入 `1.0.0` 程序集/文件版本元数据，同步更新 `RimeNativeInputEngine` 分发版本与更新检查 `User-Agent` 及 SemVer 预发布标签兼容。

---

## [v0.9.4] - 2026-12-10

### 🐛 问题修复与数据安全 (Fixed & Safety)
- **修复 ECDICT 后台加载与查词并发竞态，并增强英文词形还原**：`EcdictLocalDictionary` 改为构建新表后原子引用替换，杜绝启动加载期间查词的并发异常；词干还原新增双写辅音过去式（`stopped` / `committed`）、所有格（`user's`）及比较级/最高级（`faster` / `easier` / `biggest`）。
- **修复划词替换剪贴板占用时误贴旧内容 & 消除伪造修饰键抬起**：`SendCleanCtrlC` / `SendCleanCtrlV` 仅对实际按下的修饰键补发 `KEYUP`，避免向 TSF 注入多余的 `Shift` 抬起事件；`ReplaceSelectionWithTextAsync` 写入剪贴板增加重试，失败即中止粘贴，并将 Electron 粘贴等待窗口提升至 180ms。
- **修复多条同名历史记录取消收藏失效 & 全量配置原子落盘**：`TranslationHistoryStore.ToggleStar` 同步更新全部同词条星标状态；`settings.json` 与 `history.json` 全部升级为临时文件 + `File.Move` 原子写入，防止崩溃或断电导致配置损坏。
- **修复中译英划词复制提示文案**：复制英文译文时准确提示「已复制英文译文到剪贴板」。

### ⚡ 性能优化 (Performance)
- **系统主题注册表 3 秒缓存 & 划词浮窗冻结画刷**：`Win32WindowHelper.ShouldUseLightTheme("Auto")` 增加 3 秒缓存消除每次按键读取注册表；`SelectionPopupWindow` 改为静态冻结画刷，消除每次弹窗的画刷对象分配。

---

## [v0.9.3] - 2026-12-10

### 🐛 问题修复 (Fixed)
- **修复离线 NMT 长段翻译误切分 URL / 版本号 / 小数点 / 文件名**：优化 `nmt_worker.py` 分句正则，英文 `. ! ? ;` 仅在后接空白字符时切分，避免 `github.com`、`v0.9.3`、`3.14`、`Program.cs` 等被拆断导致译文错乱。
- **修复浅色主题下模式切换 Toast 仍显示深色背景**：抽取 `FloatingPreviewWindow.ApplyFloatingTheme()` 并在 `ShowStatusToast` 与 `ApplySnapshot` 中统一应用。
- **修复云端切换接口地址/区域时命中旧缓存**：将 `ApiBaseUrl`、`AzureEndpoint`、`AzureRegion` 纳入 `SwitchableTranslationProvider` LRU 缓存键。
- **修复切换模糊音/每页候选数后 Rime 丢失拼音方案（关键修复）**：修复用户目录 `default.custom.yaml` 缺少 `schema_list` 覆盖共享配置导致 `transime_pinyin` / `transime_flypy` 失效的问题；同时冷启动与导入备份后立即同步 `default.custom.yaml` 与 Rime 偏好设置。

### ⚡ 性能与体验增强 (Performance & UX)
- **候选栏零重建控件池**：`FloatingPreviewWindow` 预分配 9 格可复用候选胶囊控件，打字与翻页时仅更新文本与样式，消除每次按键重建 WPF 视觉树的开销。
- **控制台可视化管理默认英文应用名单**：新增「默认英文直出应用名单」输入框、「保存名单」与「清空记忆」按钮，并将已记忆的应用模式纳入配置一键备份与恢复。
- **HTTP 429 尊重 `Retry-After` 响应头 & 命名管道双监听池**：云端限流重试优先遵循服务端 `Retry-After`（安全限幅 200ms–3s）；`NamedPipeServer` 保持双并发监听实例，降低多进程快速切换时的 `ERROR_PIPE_BUSY` 竞争。

---

## [v0.9.2] - 2026-12-10

### ✨ 新增功能与体验优化 (Added & Improved)
- **按应用记忆中/英模式跨重启持久化 & 默认英文应用预设**：新增 `PerAppModeStore`（持久化至 `%LOCALAPPDATA%\TransIME\app-modes.json`），重启 TransIME 或电脑后自动恢复各应用的中/英输入记忆；支持 `DefaultEnglishApps` 配置项按进程名预设默认英文直出应用（用户手动切换仍优先覆盖）。
- **托盘切换模式同步写入按应用记忆**：通过系统托盘菜单切换中/英模式时同步记录当前应用的模式偏好，切出再切回不再被旧状态覆盖。
- **TSF `Activate` 初始状态即时同步**：按 `Win + Space` 激活 TransIME 时主动向 Host 同步当前焦点窗口状态与中/英模式，消除首次按键前的状态不同步窗口。
- **动态托盘图标缓存**：缓存 `中` / `EN` / `译` / `草` / `繁` 5 枚动态徽章图标，消除每次按 `Shift` 切换模式时的 GDI+ 重复分配，并在退出时统一释放句柄。
- **TSF IPC 按键热路径零流分配**：将 `PipeClient` 的 JSON 序列化由 `std::ostringstream` 改为栈上 `snprintf` 缓冲区、整数解析由 `std::stoll(substr)` 改为 `std::strtoll`，降低目标应用 UI 线程按键延迟。

### 🛡️ 稳定性加固与工程保障 (Hardening & CI)
- **UIA 选区取词 DLL 加固（`TransImeUia.dll`）**：移除在 `DllMain` Loader Lock 期间析构 COM 的 `thread_local` 持有者，改为单次调用内显式 `CoInitializeEx` / `Release` / `CoUninitialize`；并在构建脚本中为 `TransImeUia.dll` 同步启用 `-fno-devirtualize`。
- **新增日常 Windows CI 工作流**：新增 `.github/workflows/ci.yml`，在 `push main` 和 PR 时自动以 `-Werror` 编译 `TransImeTsf.dll` / `TransImeUia.dll`、构建 `TransIme.Host` 并运行核心自动化测试。

---

## [v0.9.1] - 2026-12-10

### 🐛 问题修复 (Fixed)
- **修复 WorkBuddy（Electron/Chromium）中单击 `Shift` / `Ctrl + Space` 无法切换中英**：通过 TSF `ITfKeystrokeMgr::PreserveKey` 注册 `Shift`（抬起触发）与 `Ctrl + Space` 保留键，并结合 `OnPreservedKey`、`OnKeyDown`/`OnKeyUp` 兜底、组合键防误切（`Shift+A`/`Shift+Enter`）、500ms 单击时长阈值及 120ms 去重防抖，确保在 Electron/Chromium 应用中稳定切换中英模式。
- **修复 Electron 隐私属性输入框被误判为密码框**：从 `IsRangePasswordOrPinScope` 移除 `IS_PRIVATE (62)` 判定，仅保留标准密码与 PIN 作用域（`IS_PASSWORD`、`IS_NUMERIC_PIN`、`IS_ALPHANUMERIC_PIN`），避免普通 Electron 聊天/编辑框被错误旁路。
- **修复「按应用记忆中/英模式」继承污染与托盘未刷新**：仅在用户主动切换中/英模式时写入当前应用的记忆表，切出应用时不再自动覆写，避免从终端/资源管理器的英文态切入新应用后将新应用污染为英文直出；自动恢复应用模式时同步触发快照通知刷新托盘图标。

### 🛡️ 稳定性加固 (Hardening)
- **TSF 编译加固（`-fno-devirtualize`）**：为 `TransImeTsf.dll` 的 MinGW `g++ -O2` 编译命令增加 `-fno-devirtualize`，防止编译器对外部 COM 虚表调用激进去虚化引发 Chromium 地址栏崩溃。

---

## [v0.9.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **程序员变量命名一键切换（`Ctrl + K` / 浮窗按钮）**：中文译英预览就绪后，按 `Ctrl + K` 或点击浮窗「命名 Ctrl+K」即可实时循环切换 **标准句子 → `camelCase` → `PascalCase` → `snake_case` → `kebab-case` → `CONSTANT_CASE`**，按空格直接上屏代码变量名！
- **系统托盘「翻译剪贴板文本」与繁体状态同步**：托盘右键新增「翻译剪贴板文本」与「繁体中文输出」开关；切换繁体模式后托盘图标自动切换为 **`繁`** 徽章。

### 🐛 问题修复 (Fixed)
- **修复真实 `librime` 下输入纯英文（无中文候选）按空格卡死**：输入 `github` 等无中文候选的字母后按空格，自动将原始英文干净上屏并结束组字态。
- **修复跨窗口切换残留拼音浮窗**：未完成组字态切到其他应用窗口时，自动收起清空旧窗口的拼音候选栏。
- **修复重启后每页候选词数量回退为 5**：启动初始化 `RimeNativeInputEngine` 时自动载入已保存的 `CandidatePageSize`（5 / 7 / 9）。

---

## [v0.8.1] - 2026-12-10

### 🐛 问题修复 (Fixed)
- **修复输入英文后输符号漏上屏导致删除顺序错乱**：
  - 补全小键盘数字与运算符（`VK_NUMPAD0–9`、`VK_DECIMAL` `.`、`+`、`-`、`*`、`/`）在组字态的拦截映射，彻底解决输入 `github` 后按小键盘 `.` 时符号提前漏入输入框而字母留在候选用词框的问题；
  - 当已输入的英文字母无中文候选（如 `github`）时，输入 `.`、`-`、`:` 等符号自动保持英文半角并与字母一并按顺序上屏（`github.`），不再误转为 `github。`，且退格删除顺序完全正常；
  - 仅在存在中文候选词时将 `-` / `=` 识别为翻页键，无候选时直接按符号输入。

---

## [v0.8.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **云端异常自动降级本地离线 NMT（高可用兜底）**：使用 Azure / OpenAI / DeepSeek / 通义千问等云端引擎时，如遇断网、超时或限流（HTTP 429/5xx），自动无缝切换至内置离线 NMT 返回译文（保留术语表保护，且不污染云端缓存），打字翻译永不中断。
- **配置与生词本一键备份 / 导入恢复**：控制台「概览」页新增跨设备迁移卡片，一键导出所有设置、术语表与生词本为 JSON（不含本机加密 API Key），重装或换机时一键无损合并恢复。
- **划词浮窗支持鼠标拖拽移动**：在划词卡片上按住左键即可自由拖动位置，避免遮挡正在阅读的正文内容。
- **快捷符号与序号智能候选**：新增 `jiantou`（`→ ← ↑ ↓ ↔`）、`fuhao`（`✓ ✗ ★ ☆ • ± × ÷ ℃`）与 `xuhao`（`①–⑨`）拼音智能候选。

---

## [v0.7.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **`v` 模式内联计算器 & 中文/金额大写转换**：在中文输入态输入 `v` 后跟数字或四则运算即可实时转换与计算：
  - 纯数字（如 `v1234`、`v123.45`）自动提供中文小写（`一千二百三十四`）、财务大写（`壹仟贰佰叁拾肆`）、人民币大写（`壹佰贰拾叁元肆角伍分`）与千分位格式；
  - 数学表达式（如 `v(15+25)*3`、`v2^10`）实时安全计算并置顶结果与完整等式（支持 `+ - * / % ^ ()`，与小鹤双拼零冲突）。
- **划词浮窗一键收藏生词（`☆ / ★`）& 生词本筛选**：划词弹窗右上角新增收藏按钮，一键加入生词本；控制台历史页面新增 **`★ 生词本`** 独立筛选与每条记录快捷星标切换，导出 CSV 同步包含收藏列。
- **悬浮窗外观主题自适应**：控制台新增 **悬浮窗外观主题** 设置（`赛博深色` / `纯净浅色` / `跟随系统`），自动读取 Windows 11 浅色/深色模式并实时作用于候选栏与划词卡片。
- **候选栏鼠标滚轮翻页**：鼠标悬停在候选栏上滚动滚轮即可快速上下翻页。

### 🐛 问题修复 (Fixed)
- **修复划词离线朗读（TTS）重叠与 COM 泄漏**：复用单一 `SAPI.SpVoice` 实例，连续点击 `🔊` 时干净打断上一段朗读而非叠音。
- **修复智能候选词方向键导航边界**：候选栏方向键移动改为基于合并动态候选后的实际数量，避免无法用方向键选中日期/Emoji/v 模式候选。

---

## [v0.6.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **默认上屏模式自由切换**：在控制面板新增「默认中文直接上屏」开关，可在「国内输入法习惯（空格直接上屏中文，按 `Tab` 翻译）」与「原版整句草稿模式（实时译英预览，空格上屏译文）」之间自由切换。
- **模糊音支持**：新增模糊音开关（支持 `z/zh`、`c/ch`、`s/sh`、`l/n`、`in/ing`、`en/eng`、`an/ang`），自动生成 `transime_pinyin.custom.yaml` 并热部署。
- **实时简繁切换**：支持 `Ctrl + Shift + F` 全局快捷键在简体 / 繁体输出之间实时切换（基于 Windows 原生 `LCMapStringEx`，悬浮栏显示 `繁` 徽章）。
- **智能日期/时间/星期与 Emoji 候选**：输入 `rq`/`riqi`（日期）、`sj`/`shijian`（时间）、`xq`/`xingqi`（星期）及常用 Emoji 拼音（如 `kaixin`、`zan`、`aixin`、`jiayou` 等）自动置顶快捷候选。
- **候选栏高度定制**：支持在控制面板切换 **横排 / 竖排** 布局、每页候选数量（**5 / 7 / 9** 个，支持数字键 `1–9` 选词）与候选字体大小（**13 / 14 / 16 / 18 px**）。
- **UWP / AppContainer 管道兼容**：为命名管道增加 `ALL APPLICATION PACKAGES`（`S-1-15-2-1`）读写权限，支持 Windows 商店应用与现代沙箱应用正常输入。
- **GitHub 自动更新检查**：控制面板右上角新增「检查更新」按钮，支持启动静默检测最新 Release 并在顶部弹出下载提示栏。

### 🐛 问题修复 (Fixed)
- **中英混排划词/输入方向误判**：将原有的「含任意汉字即判为中文」升级为主导语言占比判定（`IsPrimarilyChinese`），彻底修复英文句子中夹带少量中文词汇时被误判为中译英的问题。

---

## [v0.5.1] - 2026-12-10

### ⚡ 性能优化与体验增强 (Performance & UX)
- **256 条内存 LRU 翻译缓存**：高频短句与重复划词命中缓存毫秒级返回，显著减少云端 API 费用与本地 NMT 推理耗时。
- **HWND 进程名缓存 & PipeSecurity 复用**：降低高频按键与跨窗口切换时的系统调用开销。
- **历史记录搜索与筛选**：翻译历史与生词本页面新增实时关键词检索、类型筛选（全部 / 中译英 / 英译中 / 划词）与 CSV 导出。

---

## [v0.5.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **按应用自动记忆中/英模式（Per-App Mode Memory）**：在 IDE/终端中保持英文直出，切回聊天/文档软件自动恢复中文模式。
- **翻译历史与生词本**：本地持久化保存输入翻译与划词查询记录，支持一键收藏生词、离线发音与导出。
- **盘古之白（中英自动空格）**：中英文混排输出时自动在汉字与英文/数字间插入规范空格。
- **划词弹窗 `Enter` 一键替换** & **自动朗读（Auto-TTS）**。
- **离线 NMT 双向静默预热**：后台自动预热中→英与英→中双模型，消除首次翻译冷启动延迟。
- **LLM 主流厂商一键预设**：内置 DeepSeek、通义千问、硅基流动、OpenAI、Gemini、Ollama 一键填充配置。
- **深色标题栏与下拉框主题统一**：全面适配 Windows 11 DWM 沉浸式暗色标题栏。

---

## [v0.4.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **双向划词翻译**：划词热键自动识别中/英选区，同时支持英译中（含 ECDICT 词典释义）与中译英。
- **专有名词术语表（Glossary）**：支持自定义固定译名映射，翻译结果严格遵循术语表。
- **大模型风格语气预设 & `<think>` 标签自动清洗**：支持自然、专业、简洁、学术等翻译语气，并自动剥离推理模型思考过程。
- **离线 TTS 语音朗读**：划词卡片内置 `🔊` 离线发音按钮。
- **动态系统托盘图标与科技感视觉重构**：全新赛博科技风图标、渐变浮窗边框与动态中/英/繁状态角标。

---

## [v0.3.1] - 2026-12-10

### 🐛 问题修复与体验打磨 (Fixed & Improved)
- 将英译中输入模式切换热键调整为 `Ctrl + Shift + Q`，避免与常用软件冲突。
- 修复 `Caps Lock` 开启与数字输入在英译中模式下的处理逻辑；取消或退格时自动清理 ECDICT 提示。
- 优化安装程序：安装完成后自动静默启动 `TransIme.Host.exe --minimized`；系统托盘新增快捷模式切换菜单。

---

## [v0.3.0] - 2026-12-10

### ✨ 新增功能 (Added)
- **新增「英译中」双向输入模式**：直接打英文句子，按 `Tab` 预览中文译文，按空格上屏。
- **划词一键原地替换**：划词浮窗新增「替换为译文」按钮，自动替换当前选中文本。
- **英文单词直译开关**：支持自由切换「附带 ECDICT 词典详解」或「仅简洁直译」。
- **设置页面重构**：按场景重新分组，结构更清晰直观。

---

## [v0.2.0] - 2026-12-09

### ✨ 重大变更与核心修复 (Major Changes & Fixes)
- **默认改为国内输入法习惯**：空格/数字选词直接上屏中文，按 `Tab` 触发译英预览，再按空格上屏英文。
- **修复 Chromium / Electron 应用闪退（`0xc000041d`）**：将 `ITfInputScopeExternal` 移出匿名命名空间，彻底解决 GCC `-O2` 虚函数去虚化导致的 Antigravity、豆包等应用崩溃问题。
- **修复安装过程误关桌面 (`explorer.exe`)**：Inno Setup 设置 `CloseApplications=no`，覆盖安装不再关闭资源管理器。
- **修复 `Caps Lock` 大写字母拦截问题**：大写锁定时直接进程内零延迟透传大写英文。

---

## [v0.1.0] - 2026-12-07

### 🎉 首次发布 (Initial Release)
- Windows TSF 双进程隔离架构（`TransIme.Tsf` + `TransIme.Uia` + `TransIme.Core` + `TransIme.Host` + `TransIme.Nmt`）。
- 集成 `librime 1.18.0` + 雾凇拼音、CTranslate2 离线 NMT、Azure Translator、OpenAI 兼容接口与 ECDICT 词库。
