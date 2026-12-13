<div align="center">
  <img src="assets/transime-icon-512.png" alt="TransIME Logo" width="112" height="112" />
  <h1>TransIME</h1>
  <p><strong>Windows 原生双向中英翻译输入法 & 全局智能划词工具</strong></p>
  <p>支持纯本地离线 NMT 与主流云端大模型 · 零延迟中文直出 · 按需一键双向互译 · 双进程安全隔离</p>

  <p>
    <a href="https://github.com/zkai243/TransIME/releases/latest">
      <img src="https://img.shields.io/github/v/release/zkai243/TransIME?style=flat-square&color=00b4d8&label=Release" alt="Latest Release" />
    </a>
    <a href="https://github.com/zkai243/TransIME/actions/workflows/release-windows.yml">
      <img src="https://img.shields.io/github/actions/workflow/status/zkai243/TransIME/release-windows.yml?style=flat-square&label=Windows%20Build" alt="Build Status" />
    </a>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-0078d4?style=flat-square&logo=windows" alt="Platform" />
    <img src="https://img.shields.io/badge/Stack-C%2B%2B20%20%7C%20.NET%208%20%7C%20TSF-6c5ce7?style=flat-square" alt="Tech Stack" />
    <a href="LICENSE">
      <img src="https://img.shields.io/github/license/zkai243/TransIME?style=flat-square&color=2ecc71" alt="License" />
    </a>
    <a href="https://github.com/zkai243/TransIME/stargazers">
      <img src="https://img.shields.io/github/stars/zkai243/TransIME?style=flat-square&color=f1c40f" alt="Stars" />
    </a>
  </p>

  <p>
    <strong>简体中文</strong> · <a href="README_EN.md">English</a>
  </p>

  <p>
    <a href="#-快速安装">快速安装</a> •
    <a href="#-核心亮点">核心亮点</a> •
    <a href="#-快捷键速查">快捷键速查</a> •
    <a href="#-双进程安全架构">系统架构</a> •
    <a href="#-从源码构建">源码构建</a> •
    <a href="CHANGELOG.md">更新日志</a>
  </p>
</div>

---

<p align="center">
  <img src="assets/transime-demo.gif" alt="TransIME Demo — 中文整句译英 & 全局英汉划词演示" width="880" />
</p>

> [!TIP]
> **🎉 最新版 `v1.0.12` 已发布！**
> - **全新轻量版（Lite）& 软件内一键下载离线模型**：提供体积大幅缩减的 Lite 安装包/便携包，内置中文输入法、ECDICT 词典与云端大模型，需要离线翻译时可在软件内免管理员权限一键按需下载双向离线模型。
> - **Apple 风格 UI & 7 页清晰归类**：控制台按 macOS 系统设置重构，支持实时候选窗预览、输入框占位提示、Apple 风格托盘菜单、高清重制图标与「浅色 / 深色 / 跟随系统」实时热切换。
> - **SSE 流式预览 & 智能更新日志**：OpenAI 兼容大模型支持边生成边刷新悬浮窗译文；发现更新自动展示更新日志并支持自由选择/跳过（重大修复自动强提醒）与国内镜像兜底。
> - 👉 查看完整变更记录：[CHANGELOG.md](CHANGELOG.md)

---

## 📦 快速安装

前往 [**GitHub Releases**](https://github.com/zkai243/TransIME/releases/latest) 下载最新版本（支持 Windows 10 / 11 64 位）：

| 安装方式 | 文件名 | 说明 |
| :--- | :--- | :--- |
| **完整离线安装程序（推荐）** | `TransIME-Setup-v1.0.12-win-x64.exe` | 内置双方向离线 NMT 模型，开箱即用无需联网，自动注册系统输入法并无缝覆盖升级 |
| **轻量版安装程序（体积小）** | `TransIME-Setup-v1.0.12-Lite-win-x64.exe` | 不含离线模型，极致轻量；可直接使用云端 API，或在软件内「一键按需下载离线模型」 |
| **绿色便携版（完整 / 轻量）** | `TransIME-v1.0.12-win-x64.zip` / `TransIME-v1.0.12-Lite-win-x64.zip` | 解压即用，适合进阶用户或便携环境（含注册/卸载脚本） |

安装完成后，按 **`Win + Space`** 切换至 **「TransIME 中文译英输入法」** 即可开始使用。

> [!NOTE]
> 开源安装包暂无商业代码签名证书。若 Windows 弹出「**Windows 已保护你的电脑 / 发布者未知**」提示，点击 **「更多信息」→「仍要运行」** 即可正常安装。

---

## ✨ 核心亮点

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>⌨️ 旗舰级中文输入体验</h3>
      <ul>
        <li><strong>原生 TSF 系统输入法</strong>：集成 <code>librime 1.18.0</code> + 雾凇拼音词库，支持 <strong>简体全拼 / 小鹤双拼</strong> 热切换与自定义词库导入。</li>
        <li><strong>双模式自由切换</strong>：默认国内输入法习惯（空格直接上屏中文，<code>Tab</code> 按需译英），亦可一键切回原版整句实时译英草稿模式。</li>
        <li><strong>主流实用增强</strong>：支持 <strong>模糊音</strong>、<code>Ctrl+Shift+F</code> <strong>简繁切换</strong>、<code>rq/sj/xq</code> 日期时间与 Emoji 智能候选、<strong>盘古之白</strong>中英自动空格。</li>
        <li><strong>按应用记忆状态</strong>：在 IDE/终端自动保持英文直出，切回聊天软件自动恢复中文输入。</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>🌐 离线 NMT + 云端大模型双向互译</h3>
      <ul>
        <li><strong>纯本地离线双向 NMT</strong>：内置 CTranslate2 int8 量化模型，免联网免 Key，后台双方向静默预热，热推理仅 <strong>~60 ms/句</strong>。</li>
        <li><strong>主流云端引擎全适配</strong>：原生支持 <strong>Azure Translator v3</strong>、<strong>Ollama</strong> 与 <strong>OpenAI 兼容接口</strong>（一键预设 DeepSeek / 通义千问 / 硅基流动 / OpenAI / Gemini）。</li>
        <li><strong>专业翻译增强</strong>：支持 <strong>SSE 流式实时预览</strong>、<strong>专有名词术语表 (Glossary)</strong>、多风格语气预设、推理模型 <code>&lt;think&gt;</code> 自动清洗、<strong>256 条内存 LRU 缓存</strong>与离线 NMT 闲置内存回收。</li>
        <li><strong>双向英译中输入</strong>：<code>Ctrl+Shift+Q</code> 开启英译中模式，打英文按 <code>Tab</code> 译中文上屏。</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🔍 全局双向划词、词典与生词本</h3>
      <ul>
        <li><strong>智能语种判定</strong>：自动区分中/英及中英混排选区，无需手动切换方向。</li>
        <li><strong>一键原地替换 & 离线发音</strong>：划词卡片支持 <code>Enter</code> 直接替换原文，内置 <strong>ECDICT 57,841 词条词典</strong> 与 <code>🔊</code> 离线 TTS 语音朗读。</li>
        <li><strong>历史记录与生词本</strong>：自动归档翻译记录，支持实时关键词搜索、按类型筛选、收藏生词与 <strong>CSV 导出</strong>。</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>🛡️ Apple 风格美学与军工级稳定性</h3>
      <ul>
        <li><strong>Apple 风格无焦点浮窗</strong>：控制台、候选窗、划词卡片与托盘图标统一采用 macOS / iOS 风格（浅色 / 深色 / 跟随系统实时热切换），支持横/竖排、5/7/9 候选数、13–18 px 字号与 <code>PerMonitorV2</code> 多屏精准跟随。</li>
        <li><strong>双重密码框隐私旁路</strong>：自动识别 Win32 <code>ES_PASSWORD</code> 与现代应用 <code>IS_PASSWORD/IS_PRIVATE/PIN</code>，密码输入绝不经过后台进程。</li>
        <li><strong>安全加密与一键更新</strong>：API Key 采用 Windows <strong>DPAPI</strong> 本机加密；支持 UWP 沙箱应用、软件内自动下载更新（可选国内镜像加速）与含自造词库的全量备份恢复。</li>
      </ul>
    </td>
  </tr>
</table>

---

## ⌨️ 快捷键速查

| 场景 | 默认快捷键 | 说明 |
| :--- | :--- | :--- |
| 切换系统输入法 | `Win + Space` | 切至 **TransIME** |
| 中 / 英直出切换 | 单击 `Shift` 或 `Ctrl + Space` | 英文直出模式与 `Caps Lock` 进程内零延迟透传 |
| 中文选词、翻页与定字 | `Space` / `1–9` / `-` `=` / `[` `]` | 默认直接上屏中文；支持 `PageUp`/`PageDown`/`,``.`（可选）翻页、`[`/`]` 以词定字；`Enter` 上屏原始拼音；`Shift + 字母` 直出大写英文 |
| 触发翻译 / 重译 | `Tab`（可自定义）或 `Ctrl + Enter` | 异步翻译当前输入并在浮窗预览；预览时再按可重译 |
| 确认译文上屏 / 切变量命名 | `Space` / `Ctrl + K` | 空格原子上屏译文；中译英预览态按 `Ctrl + K` 循环切换 `camelCase`/`PascalCase`/`snake_case`/`kebab-case`/`CONSTANT_CASE` |
| 取消预览 / 清空 | `Esc` | 首次取消预览并保留草稿（可编辑、重译或 `Shift + Enter` 原样上屏）；再次清空 |
| 整句草稿模式 | `Ctrl + Shift + E` | 临时开启多句带标点累积草稿模式，整段译英；再按退出 |
| 英译中输入模式 | `Ctrl + Shift + Q` | 直接打英文句子，按 `Tab` 译为中文，按 `Space` 上屏 |
| 简 / 繁体实时切换 | `Ctrl + Shift + F` | 实时切换简体/繁体中文输出（浮窗显示 `繁` 徽章） |
| 中 / 英标点切换 | `Ctrl + .` | 切换全角/半角标点（数字后的 `.` 与 `:` 自动保持半角，如 `3.14`、`19:30`） |
| 全局双向划词翻译 | `Ctrl + Shift + D` / `Ctrl + Alt + T` | 自动识别中英选区，`Enter` 一键原地替换，支持 `🔊` 离线朗读 |
| 快捷智能候选与计算器 | 输入 `v1234` / `v(15+25)*3` / `rq` / `sj` / `kaixin` | 支持内联四则运算、中文/人民币大写、当前日期时间星期及常用 Emoji 表情候选 |

---

## 🏗️ 双进程安全架构

TransIME 将注入目标应用的轻量级 TSF 薄壳与后台推理/UI 彻底解耦：任何情况下后台繁忙或未运行，TSF 均在 60–80 ms 内超时自动 **fail-open** 放行，确保绝不卡死目标软件。

```mermaid
flowchart LR
  subgraph TargetApp["目标应用进程 (Win32 / Electron / UWP)"]
    TSF["TransIme.Tsf.dll\n(C++20 COM TSF 薄壳)\n密码框旁路 · 零IPC直出"]
  end

  subgraph HostApp["TransIme.Host.exe (.NET 8 WPF 后台宿主)"]
    Pipe["Overlapped Named Pipe\n(含 AppContainer ACL)"]
    SM["TransIme.Core\n异步状态机 · 256条LRU缓存\n术语表 · 盘古之白 · 生词本"]
    Rime["librime 1.18.0\n雾凇拼音 · 双拼 · 模糊音"]
    UIA["TransIme.Uia.dll\n(原生 CUIAutomation8 取词)"]
    UI["无焦点浮窗 & Fluent 控制台\nPerMonitorV2 · 托盘 · 自动更新"]
  end

  subgraph Engines["多通道翻译后端"]
    NMT["TransIme.Nmt\n(本地 CTranslate2 int8\n双向离线预热)"]
    Cloud["Azure / OpenAI / DeepSeek\nQwen / Gemini / Ollama"]
    Dict["ECDICT 本地词库\n(57,841 词条 + TTS)"]
  end

  TSF <-->|"60-80ms 超时保护"| Pipe
  Pipe <--> SM
  SM <--> Rime
  SM <--> UIA
  SM --> UI
  SM <--> NMT
  SM <--> Cloud
  SM <--> Dict
```

<details>
<summary><strong>📂 查看项目目录结构</strong></summary>

```text
TransIME/
├── src/
│   ├── TransIme.Tsf/       # C++20 Windows TSF COM DLL（系统输入法薄壳）
│   ├── TransIme.Uia/       # C++20 原生 CUIAutomation8 跨进程选区取词 DLL
│   ├── TransIme.Core/      # .NET 8 零第三方依赖核心库（状态机/翻译通道/词典/配置）
│   ├── TransIme.Host/      # .NET 8 WPF 控制面板、无焦点浮窗、托盘与自动更新
│   └── TransIme.Nmt/       # Python CTranslate2 + SentencePiece 本地离线 NMT 进程
├── tests/
│   └── TransIme.Core.Tests/# 28 项自动化验收与回归测试套件
├── scripts/                # 编译、注册、卸载与便携打包 PowerShell 脚本
├── installer/              # Inno Setup 6 安装程序脚本
└── .github/                # CI/CD 自动构建发布工作流与 Issue/PR 模板
```

</details>

---

## 🛠️ 从源码构建

### 环境要求
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- `w64devkit` / MinGW-w64 (`g++` C++20)
- （可选）[Inno Setup 6](https://jrsoftware.org/isinfo.php)（用于生成单文件安装程序）

### 编译与打包命令

```powershell
# 1. 一键编译 C++ TSF/UIA DLL + .NET 8 Host + 运行全部 32 项自动化验收与回归测试
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. 开发环境注册 / 卸载系统输入法（需管理员 UAC 确认）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\register-ime.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\unregister-ime.ps1

# 3. 打包绿色便携版 ZIP（输出至 release/TransIME-v0.9.0-win-x64.zip）
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1

# 4. 构建 Inno Setup 6 单文件安装程序（输出至 release/TransIME-Setup-v0.9.0-win-x64.exe）
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\TransIME.iss
```

---

## 🤝 参与贡献与致谢

- 欢迎提交 [Issue](https://github.com/zkai243/TransIME/issues) 反馈 Bug 或提出功能建议，也欢迎直接提交 Pull Request，详见 [CONTRIBUTING.md](CONTRIBUTING.md)。
- 感谢 [LINUX DO](https://linux.do) 社区的支持、交流与宝贵建议！
- 本项目基于 [MIT License](LICENSE) 开源；第三方词库与离线模型署名详见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

<div align="center">
  <sub>如果 TransIME 提升了你的跨语言输入效率，欢迎点一颗 ⭐ Star 支持！</sub>
</div>
