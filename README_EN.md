<div align="center">
  <img src="assets/transime-icon-512.png" alt="TransIME Logo" width="112" height="112" />
  <h1>TransIME</h1>
  <p><strong>Native Windows Bidirectional Chinese–English Translation IME & Global Selection Lookup</strong></p>
  <p>Offline Local NMT & Cloud LLMs · Direct Chinese Typing · On-Demand Bidirectional Translation · Dual-Process Fail-Open Architecture</p>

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
    <a href="README.md">简体中文</a> · <strong>English</strong>
  </p>

  <p>
    <a href="#-quick-install">Quick Install</a> •
    <a href="#-key-features">Key Features</a> •
    <a href="#-keyboard-shortcuts">Shortcuts</a> •
    <a href="#-architecture">Architecture</a> •
    <a href="#-build-from-source">Build from Source</a> •
    <a href="CHANGELOG.md">Changelog</a>
  </p>
</div>

---

<p align="center">
  <img src="assets/transime-demo-en.gif" alt="TransIME Demo — Bidirectional Chinese–English IME & Global Selection Translation" width="880" />
</p>

> [!TIP]
> **🎉 TransIME `v1.1.1` is Out!**
> - **Major Screenshot OCR Accuracy & Translation Upgrade**: Added 2×/3× bicubic upscaling with background-matched quiet-zone padding, multi-engine (`en-US` + `zh-Hans`) ECDICT-assisted scoring, adaptive contrast/grayscale retry for scans & dark mode, smart wrapped-line merging, and ALL-CAPS heading normalization.
> - **Direct Key-Press Hotkey Recorder & First-Launch Guide**: Click and press any key combo directly to customize translation, selection, or screenshot (`Ctrl + Alt + S`) shortcuts; includes a dismissible 2-step onboarding card and one-click IME registration repair.
> - **Multi-Language Cloud Translation & Lite Edition**: Translate Chinese into English, Japanese, Korean, French, German, Spanish, or Russian via Cloud LLMs / Azure; compact Lite installer supports cancellable one-click on-demand offline model download.
> - 👉 Full release history: [CHANGELOG.md](CHANGELOG.md)

---

## 📦 Quick Install

Download the latest release from [**GitHub Releases**](https://github.com/zkai243/TransIME/releases/latest) (Windows 10 / 11 x64):

| Package | Filename | Notes |
| :--- | :--- | :--- |
| **Full Offline Installer (Recommended)** | `TransIME-Setup-v1.1.1-win-x64.exe` | Includes bundled bidirectional offline NMT models for instant offline translation, registers TSF IME automatically |
| **Lite Installer (Compact)** | `TransIME-Setup-v1.1.1-Lite-win-x64.exe` | Compact download without offline models; use cloud LLMs or download offline models on demand inside Settings |
| **Portable ZIP (Full / Lite)** | `TransIME-v1.1.1-win-x64.zip` / `TransIME-v1.1.1-Lite-win-x64.zip` | Extract and run (includes register/unregister PowerShell scripts) |

After installation, press **`Win + Space`** and select **TransIME** to start typing.

> [!NOTE]
> The open-source installer is currently unsigned. If Windows SmartScreen shows **"Windows protected your PC / Unknown publisher"**, click **"More info" → "Run anyway"** to proceed with installation.

---

## ✨ Key Features

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>⌨️ Native Windows Pinyin Experience</h3>
      <ul>
        <li><strong>Native TSF IME</strong>: Powered by <code>librime 1.18.0</code> + Rime-Ice Simplified Chinese dictionaries, with live hot-switching between <strong>Full Pinyin</strong> and <strong>Xiaohe Double Pinyin</strong> plus custom dictionary import.</li>
        <li><strong>Dual Input Workflows</strong>: Direct Chinese commit by default (<code>Space</code> commits Chinese, <code>Tab</code> translates on demand), or toggle back to real-time sentence draft mode anytime.</li>
        <li><strong>Everyday IME Utilities</strong>: Supports <strong>Fuzzy Pinyin</strong>, <code>Ctrl+Shift+F</code> <strong>Simplified ↔ Traditional</strong> conversion, <code>rq/sj/xq</code> Date/Time & Emoji smart candidates, and automatic <strong>Pangu spacing</strong>.</li>
        <li><strong>Per-App Mode Memory</strong>: Remembers English direct mode in IDEs/terminals and Chinese mode in chat/writing apps automatically.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>🌐 Offline NMT + Cloud LLM Backends</h3>
      <ul>
        <li><strong>Local Offline Bidirectional NMT</strong>: Bundled CTranslate2 int8 models with zero API keys required; silent background dual-direction warmup delivers <strong>~60 ms/sentence</strong> warm inference.</li>
        <li><strong>Cloud & Local LLM Ready</strong>: Built-in support for <strong>Azure Translator v3</strong>, local <strong>Ollama</strong>, and <strong>OpenAI-compatible APIs</strong> (one-click presets for DeepSeek, Qwen, SiliconFlow, OpenAI, and Gemini).</li>
        <li><strong>Smart Translation Pipeline</strong>: Live <strong>SSE streaming preview</strong>, custom proper-noun <strong>Glossary</strong>, tone presets, automatic <code>&lt;think&gt;</code> tag stripping, <strong>256-entry LRU cache</strong>, and idle NMT RAM reclaim.</li>
        <li><strong><code>EN → ZH</code> Input Mode</strong>: Press <code>Ctrl+Shift+Q</code> to type English sentences, preview Chinese with <code>Tab</code>, and commit with <code>Space</code>.</li>
      </ul>
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>🔍 Global Selection Lookup & Vocabulary</h3>
      <ul>
        <li><strong>Auto Direction Detection</strong>: Accurately classifies English, Chinese, and mixed-language selections without manual switching.</li>
        <li><strong>In-Place Replace & Offline TTS</strong>: Press <code>Enter</code> on the lookup card to replace selected text in place; includes <strong>ECDICT (57,841 entries)</strong> and <code>🔊</code> offline speech playback.</li>
        <li><strong>History & Vocabulary Book</strong>: Persistent local history with real-time search, type filtering, starred vocabulary, and <strong>CSV export</strong>.</li>
      </ul>
    </td>
    <td width="50%" valign="top">
      <h3>🛡️ Stability, Privacy & Customization</h3>
      <ul>
        <li><strong>Refreshed Non-Activating UI</strong>: Unified modern Light &amp; Dark design across Control Panel, candidate bar, lookup popover, and tray icon with live Windows theme sync, horizontal/vertical layouts, and <code>PerMonitorV2</code> multi-DPI tracking.</li>
        <li><strong>Dual Password-Field Bypass</strong>: Automatically bypasses both Win32 <code>ES_PASSWORD</code> and modern TSF <code>IS_PASSWORD/IS_PRIVATE/PIN</code> fields inside the target process.</li>
        <li><strong>Secure & UWP-Ready</strong>: API keys encrypted with Windows <strong>DPAPI</strong>; Named Pipe ACL supports UWP/AppContainer apps; built-in GitHub release update checker.</li>
      </ul>
    </td>
  </tr>
</table>

---

## ⌨️ Keyboard Shortcuts

| Scenario | Default Shortcut | Description |
| :--- | :--- | :--- |
| Switch System IME | `Win + Space` | Switch to **TransIME** |
| Chinese / English Direct Toggle | Tap `Shift` or `Ctrl + Space` | Zero-latency in-process passthrough in English direct mode & `Caps Lock` |
| Direct Chinese Typing & Paging | `Space` / `1–9` / `-` `=` / `[` `]` | Commits Chinese directly; supports `PageUp`/`PageDown`/optional `,`/`.` paging, `[` / `]` first/last char pick, and `Enter` raw Pinyin commit |
| Trigger Translation / Retranslate | `Tab` (customizable) or `Ctrl + Enter` | Translates current Pinyin or draft asynchronously; press again while previewing to retranslate |
| Confirm Translation / Code Case | `Space` / `Ctrl + K` | `Space` commits atomically; `Ctrl + K` in `ZH → EN` preview cycles `camelCase`/`PascalCase`/`snake_case`/`kebab-case`/`CONSTANT_CASE` |
| Cancel Preview / Clear Draft | `Esc` | First `Esc` cancels preview while keeping source draft (`Shift + Enter` commits raw text); second `Esc` clears draft |
| Multi-Clause Draft Mode | `Ctrl + Shift + E` | Accumulates multiple Chinese clauses & punctuation for full-sentence translation; press again to exit |
| `EN → ZH` Input Mode | `Ctrl + Shift + Q` | Type English sentences directly, press `Tab` to preview Chinese, then `Space` to commit |
| Simplified ↔ Traditional Toggle | `Ctrl + Shift + F` | Switches Simplified / Traditional Chinese output on the fly (displays `繁` badge) |
| Full-Width / Half-Width Punctuation | `Ctrl + .` | Toggles Chinese/English punctuation (`.` and `:` after digits stay half-width, e.g., `3.14`, `19:30`) |
| Global Bidirectional Selection Lookup | `Ctrl + Shift + D` / `Ctrl + Alt + T` | Auto-detects `EN → ZH` / `ZH → EN` selections; supports `Enter` in-place replacement & `🔊` offline TTS |
| Smart Quick Candidates & Calculator | Type `v1234` / `v(15+25)*3` / `rq` / `sj` / `kaixin` | Inline math calculator, Chinese/RMB uppercase numbers, live Date/Time/Weekday, and Emoji candidates |

---

## 🏗️ Architecture

TransIME isolates the lightweight TSF shell injected into target applications from the background inference and UI host. If the host is busy or unavailable, the TSF shell times out within 60–80 ms and **fails open**, never blocking normal typing.

```mermaid
flowchart LR
  subgraph TargetApp["Target App Process (Win32 / Electron / UWP)"]
    TSF["TransIme.Tsf.dll\n(C++20 COM TSF Shell)\nPassword Bypass · Zero-IPC Fast Path"]
  end

  subgraph HostApp["TransIme.Host.exe (.NET 8 WPF Host)"]
    Pipe["Overlapped Named Pipe\n(with AppContainer ACL)"]
    SM["TransIme.Core\nState Machine · 256-entry LRU\nGlossary · Pangu · Vocab Book"]
    Rime["librime 1.18.0\nRime-Ice · Double Pinyin · Fuzzy"]
    UIA["TransIme.Uia.dll\n(Native CUIAutomation8)"]
    UI["Non-Activating UI & Control Panel\nPerMonitorV2 · Tray · Updater"]
  end

  subgraph Engines["Translation Backends"]
    NMT["TransIme.Nmt\n(Local CTranslate2 int8\nDual-Direction Warmup)"]
    Cloud["Azure / OpenAI / DeepSeek\nQwen / Gemini / Ollama"]
    Dict["ECDICT Local Dictionary\n(57,841 Entries + TTS)"]
  end

  TSF <-->|"60-80ms Timeout Guard"| Pipe
  Pipe <--> SM
  SM <--> Rime
  SM <--> UIA
  SM --> UI
  SM <--> NMT
  SM <--> Cloud
  SM <--> Dict
```

<details>
<summary><strong>📂 Repository Structure</strong></summary>

```text
TransIME/
├── src/
│   ├── TransIme.Tsf/       # C++20 Windows TSF COM DLL (lightweight IME shell)
│   ├── TransIme.Uia/       # C++20 native CUIAutomation8 selection capture DLL
│   ├── TransIme.Core/      # .NET 8 zero-dependency core (state machine, backends, dict, config)
│   ├── TransIme.Host/      # .NET 8 WPF Control Panel, floating UI, tray & auto-updater
│   └── TransIme.Nmt/       # Python CTranslate2 + SentencePiece offline NMT worker
├── tests/
│   └── TransIme.Core.Tests/# 28 automated acceptance & regression tests
├── scripts/                # Build, register/unregister & portable packaging scripts
├── installer/              # Inno Setup 6 installer script
└── .github/                # CI/CD Windows release workflow & Issue/PR templates
```

</details>

---

## 🛠️ Build from Source

### Prerequisites
- Windows 10 / 11 (x64)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- `w64devkit` / MinGW-w64 (`g++` C++20)
- *(Optional)* [Inno Setup 6](https://jrsoftware.org/isinfo.php) for building the single-file installer

### Commands

```powershell
# 1. Build C++ TSF/UIA DLLs + .NET 8 Host + run all 32 automated acceptance & regression tests
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. Register / Unregister the dev TSF IME (requires Administrator UAC)
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\register-ime.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\unregister-ime.ps1

# 3. Package portable ZIP (outputs release/TransIME-v0.9.0-win-x64.zip)
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1

# 4. Build Inno Setup 6 installer (outputs release/TransIME-Setup-v0.9.0-win-x64.exe)
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\TransIME.iss
```

---

## 🤝 Contributing & Acknowledgements

- Bug reports, feature requests, and Pull Requests are very welcome! See [CONTRIBUTING.md](CONTRIBUTING.md).
- Thanks to the [LINUX DO](https://linux.do) community for feedback, testing, and support!
- Licensed under the [MIT License](LICENSE). Third-party dictionaries and offline model attributions are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

<div align="center">
  <sub>If TransIME boosts your bilingual workflow, consider giving it a ⭐ Star!</sub>
</div>
