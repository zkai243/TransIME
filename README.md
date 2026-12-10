# TransIME — Windows 中文整句译英输入法与英汉划词工具

> **版本：`v0.5.1` · MIT 开源协议 · 支持纯本地离线 NMT 与云端大模型双向翻译**
>
> **中文 | [English](README_EN.md)**

<p align="center">
  <img src="assets/transime-demo.gif" alt="TransIME Demo — 中文整句译英 & 全局英汉划词演示" width="880" />
</p>

## 一、 核心特性与架构

TransIME 采用 **双进程安全隔离架构**，将注入目标应用的 Windows TSF 输入法薄壳与后台推理/UI 完全解耦：后台异常或卡顿时自动超时降级放行（fail-open），绝不阻塞正常打字。

1. **`src/TransIme.Tsf` (C++20 / Windows TSF COM DLL)**
   - 注册为 Windows 10 / 11 正式系统输入法（`Win + Space` 切换），支持英文直出与空闲态进程内零 IPC 放行。
   - 基于 Overlapped 命名管道块读写（60–80 ms 超时保护）、`(ContextVersion, Hwnd)` 双重上下文追踪与 `ITfEditSession` 单次安全上屏。
   - **双重密码框隐私旁路**：同时识别传统 Win32 `ES_PASSWORD` 与现代浏览器/WPF/WinUI/Electron 的 TSF `GUID_PROP_INPUTSCOPE` (`IS_PASSWORD` / `IS_PRIVATE` / PIN)。
2. **`src/TransIme.Uia` (C++20 / Native COM `CUIAutomation8`)**
   - 线程级缓存 `CUIAutomation8` 原生选区取文（支持多段 `TextRangeArray` 拼接，不动剪贴板），规避 .NET 8 托管 UIA 的 `AccessViolationException`。
3. **`src/TransIme.Core` (.NET 8 核心类库，零第三方 NuGet 依赖)**
   - **异步翻译状态机 (`InputSessionStateMachine`)**：严格保障中文草稿不提前泄漏、单次上屏幂等锁、乱序丢弃、取消保留草稿、跨窗口防误写与 Unicode 字素簇安全退格。
   - **输入引擎**：集成 `librime 1.18.0` + 雾凇拼音简体词库，支持 **简体全拼** / **小鹤双拼** 即时热切换与自定义词库导入重部署。
   - **多通道翻译与性能**：默认内置 **CTranslate2 int8 离线双向 NMT**（免联网免 API Key，支持后台静默双向预热，热推理 ~60 ms/句），同时原生适配 **Azure Translator v3**、**OpenAI 兼容大模型**（DeepSeek / 通义千问 / 硅基流动 / OpenAI / Gemini 一键预设、风格语气、`<think>` 标签自动清洗）与本机 **Ollama**，内置 256 条内存 LRU 翻译缓存。
   - **安全、词典与生词本**：内置 **ECDICT 核心词库（57,841 词条，支持词形还原与离线发音）**、专有名词术语表（Glossary）、盘古之白中英自动空格、按应用自动记忆中/英模式、本地翻译历史与生词本（支持实时搜索、筛选与 CSV 导出）；API Key 通过 Windows **DPAPI** 加密存储。
4. **`src/TransIme.Host` (.NET 8 WPF 控制台与无焦点浮窗)**
   - Windows 11 Fluent 暗色控制台、单实例互斥唤醒、系统托盘常驻、开机静默自启（`--minimized`）与日志 2 MB 自动轮转。
   - `PerMonitorV2` 跨屏异构 DPI 物理像素精准定位 + `WS_EX_NOACTIVATE` 无焦点预览/划词浮窗（自动避让任务栏，剪贴板回退支持文本/HTML/图片/文件列表无损恢复）。
5. **`src/TransIme.Nmt` (Python / CTranslate2 + SentencePiece)**
   - 持久化懒加载离线双向翻译子进程（绑定 Windows Job Object 防孤儿进程），支持英译中保留英文专有名词空格及长段落自动分句并行推理。

---

## 二、 默认快捷键速查

| 场景 | 默认快捷键 | 说明 |
| :--- | :--- | :--- |
| 切换系统输入法 | `Win + Space` | 切至「TransIME 中文译英输入法」 |
| 中 / 英直出切换 | 单击 `Shift` 或 `Ctrl + Space` | 英文直出模式下所有按键进程内零延迟透传 |
| 中文选词直接上屏 | `Space` / `1–5` / `↑↓←→` / `-` `=` | 与常规中文输入法一致，选词后直接输出中文上屏；`Enter` 直接上屏拼音；`Shift + 字母` 直接输入大写英文 |
| 中 / 英标点切换 | `Ctrl + .` | 独立切换中文全角 / 英文半角标点（数字后的 `.` 和 `:` 自动保持半角，如 `3.14`） |
| 触发中译英 / 重译 | `Tab`（可自定义）或 `Ctrl + Enter` | 输入拼音后按快捷键异步翻译并在浮窗显示英文预览；预览时再按可重译 |
| 整句中译英草稿模式 | `Ctrl + Shift + E` | 开启后中文与标点累积在草稿区，方便多句带标点整句译英；再按退出 |
| 英译中输入模式 | `Ctrl + Shift + Q`（可在设置开关） | 直接输入英文句子，按 `Tab` 译为中文后按空格上屏；单词支持切换「附带 ECDICT 词典」或「仅简洁直译」 |
| 确认译文上屏 | `Space`（`Enter` 亦可） | 校验窗口句柄与上下文版本后，将译文一次性写入光标处 |
| 取消预览 / 清空 | `Esc` | 预览时首次取消并保留原文草稿（可继续编辑、重译或 `Shift + Enter` 原样上屏）；再次清空 |
| 双向划词翻译 & 替换 & 发音 | `Ctrl + Shift + D`（可自定义） / `Ctrl + Alt + T` | 自动识别中英文选区（英→中 / 中→英），支持「替换为译文」一键原地替换与 `🔊` 离线发音 |

---

## 三、 构建、测试与分发打包

```powershell
# 1. 一键编译 C++ TSF/UIA DLL + .NET 8 Host + 运行全部自动化验收与回归测试
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. 开发环境注册 / 卸载系统输入法（需管理员 UAC 确认）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\register-ime.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\unregister-ime.ps1

# 3. 构建精简绿色便携版与 ZIP 压缩包（release/TransIME-v0.5.1-win-x64.zip）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1

# 4. 构建 Inno Setup 6 单文件安装程序（release/TransIME-Setup-v0.5.1-win-x64.exe）
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\TransIME.iss
```

---

## 四、 社区与致谢

- 感谢 [LINUX DO](https://linux.do) 社区的支持、交流与反馈！
- 本项目基于 [MIT License](LICENSE) 开源，第三方词库与离线模型署名详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。
