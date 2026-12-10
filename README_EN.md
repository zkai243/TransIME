# TransIME — Windows Bidirectional Chinese–English Translation IME & Selection Lookup

> **Version: `v0.5.1` · MIT License · Offline Local NMT & Cloud LLM Bidirectional Translation**
>
> **[中文](README.md) | English**

<p align="center">
  <img src="assets/transime-demo.gif" alt="TransIME Demo — Bidirectional Chinese–English IME & Global Selection Translation" width="880" />
</p>

## 1. Key Features & Architecture

TransIME uses a **dual-process isolated architecture** that decouples the lightweight Windows TSF input method shell (injected into target apps) from the background inference & UI host. If the background host is busy or stopped, the TSF shell automatically times out and **fails open**, never blocking normal typing.

1. **`src/TransIme.Tsf` (C++20 / Windows TSF COM DLL)**
   - Registers as a native Windows 10 / 11 Text Services Framework input method (`Win + Space`), with zero-IPC in-process fast-path passthrough in English direct mode, `Caps Lock`, and idle non-composing keys.
   - Uses overlapped Named Pipe I/O (60–80 ms timeout protection), dual `(ContextVersion, Hwnd)` context tracking, and atomic `ITfEditSession` commits.
   - **Dual Password-Field Privacy Bypass**: Automatically detects both classic Win32 `ES_PASSWORD` controls and modern browser / WPF / WinUI / Electron TSF `GUID_PROP_INPUTSCOPE` (`IS_PASSWORD`, `IS_PRIVATE`, PIN).
2. **`src/TransIme.Uia` (C++20 / Native COM `CUIAutomation8`)**
   - Thread-cached native `CUIAutomation8` selection capture (multi-range `TextRangeArray` concatenation without touching the clipboard), avoiding `.NET 8` managed UIA `AccessViolationException` issues.
3. **`src/TransIme.Core` (.NET 8 Class Library, Zero Third-Party NuGet Dependencies)**
   - **Asynchronous Translation State Machine (`InputSessionStateMachine`)**: Familiar Mainland China Pinyin typing by default (direct Chinese commit on `Space` / `1–5`), plus on-demand bidirectional `ZH → EN` and `EN → ZH` translation with single-commit idempotency, out-of-order response discarding, draft preservation on cancel/error, cross-window commit guards, and Unicode grapheme-safe Backspace.
   - **Chinese Input Engine**: Powered by `librime 1.18.0` + Rime-Ice Simplified Chinese dictionaries, supporting live hot-switching between **Simplified Full Pinyin** and **Xiaohe Double Pinyin (小鹤双拼)** plus custom dictionary import & redeploy.
   - **Multi-Backend Translation & Caching**: Ships with **offline CTranslate2 int8 bidirectional NMT** (background dual-direction silent warmup, ~60 ms/sentence), **Azure Translator v3**, **OpenAI-compatible LLMs** (one-click DeepSeek / Qwen / SiliconFlow / OpenAI / Gemini presets, tone styles, automatic `<think>` tag stripping), local **Ollama** auto-detection, and a 256-entry in-memory LRU translation cache.
   - **Security, Dictionary & Vocabulary Book**: Built-in **ECDICT core dictionary (57,841 entries + offline TTS pronunciation)**, proper-noun **Glossary**, optional **Pangu spacing**, **Per-App Chinese/English mode memory**, and a local searchable **History & Vocabulary Book** with CSV export; API keys encrypted with Windows **DPAPI**.
4. **`src/TransIme.Host` (.NET 8 WPF Control Panel & Non-Activating Floating UI)**
   - Windows 11 Fluent dark Control Panel, single-instance activation, System Tray quick-mode switcher, silent startup (`--minimized`), and 2 MB automatic log rotation.
   - `PerMonitorV2` multi-monitor heterogeneous-DPI positioning + `WS_EX_NOACTIVATE` floating candidate/preview/selection popups with clickable candidates, paging controls, one-click in-place selection replacement, and lossless multi-format clipboard snapshot/restore.
5. **`src/TransIme.Nmt` (Python / CTranslate2 + SentencePiece)**
   - Persistent lazy-loaded bidirectional offline NMT worker (bound to a Windows Job Object to prevent orphan processes), preserving spaces around English proper nouns in `EN → ZH` and batching multi-line paragraphs.

---

## 2. Default Keyboard Shortcuts

| Scenario | Default Shortcut | Description |
| :--- | :--- | :--- |
| Switch System IME | `Win + Space` | Switch to **TransIME** |
| Chinese / English Direct Toggle | Tap `Shift` or `Ctrl + Space` | Zero-latency in-process passthrough in English direct mode |
| Direct Chinese Typing | `Space` / `1–5` / `↑↓←→` / `-` `=` | Commits Chinese directly like standard Chinese IMEs; `Enter` commits raw Pinyin; `Caps Lock` / `Shift + Letter` outputs uppercase English directly |
| Full-Width / Half-Width Punctuation | `Ctrl + .` | Toggles Chinese full-width vs. English half-width punctuation (`.` and `:` right after digits stay half-width automatically, e.g., `3.14`, `19:30`) |
| Trigger Translation / Retranslate | `Tab` (customizable) or `Ctrl + Enter` | Translates current Pinyin or draft asynchronously and shows preview; press again while previewing to retranslate |
| Multi-Clause `ZH → EN` Draft Mode | `Ctrl + Shift + E` | Accumulates Chinese & punctuation in the draft box for full multi-clause sentence translation; press again to exit |
| `EN → ZH` Input Mode | `Ctrl + Shift + Q` (toggleable in Settings) | Type English directly in the draft box, press `Tab` to preview Chinese, then `Space` to commit; single words support toggling **ECDICT dictionary view** vs. **direct concise translation** |
| Confirm & Commit Translation | `Space` (or `Enter`) | Verifies window handle & context version, then commits translated text once at the caret |
| Cancel Preview / Clear Draft | `Esc` | First `Esc` cancels preview while preserving source draft (edit, retranslate, or `Shift + Enter` to commit raw text); second `Esc` clears draft |
| Global Bidirectional Selection Lookup, Replace & TTS | `Ctrl + Shift + D` (customizable) / `Ctrl + Alt + T` | Auto-detects English (`EN → ZH` / ECDICT) or Chinese (`ZH → EN`) selections; supports one-click **Replace Selection** and offline `🔊` pronunciation |

---

## 3. Build, Test & Packaging

```powershell
# 1. Build C++ TSF/UIA DLLs + .NET 8 Host + run all 24 automated acceptance & regression tests
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\build-all.ps1

# 2. Register / Unregister the dev TSF IME (requires Administrator UAC)
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\register-ime.ps1
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\unregister-ime.ps1

# 3. Package slimmed portable release & ZIP (release/TransIME-v0.5.1-win-x64.zip)
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\package-release.ps1

# 4. Build Inno Setup 6 single-file installer (release/TransIME-Setup-v0.5.1-win-x64.exe)
& "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe" .\installer\TransIME.iss
```

---

## 4. Community & Acknowledgements

- Thanks to the [LINUX DO](https://linux.do) community for feedback, testing, and support!
- Released under the [MIT License](LICENSE). See [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) for third-party dictionaries and offline model attributions.
