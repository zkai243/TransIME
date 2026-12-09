# Third-Party Licenses & Notices

TransIME incorporates or bundles the following open-source software, dictionaries, and translation models. We gratefully acknowledge their authors and contributors.

---

## 1. librime (Rime Input Method Engine)
- **Project**: https://github.com/rime/librime
- **License**: BSD 3-Clause License
- **Usage**: Native `rime.dll` invoked via P/Invoke for Chinese Pinyin & Flypy double-pinyin input.

## 2. Rime Prelude & Rime-Ice Simplified Chinese Dictionaries
- **Projects**:
  - `rime/rime-prelude`: https://github.com/rime/rime-prelude (LGPL-3.0)
  - `iDvel/rime-ice` (`cn_dicts/8105.dict.yaml`, `cn_dicts/base.dict.yaml`): https://github.com/iDvel/rime-ice (GPL-3.0)
- **Usage**: Simplified Chinese Pinyin & Flypy (小鹤双拼) word dictionaries.
- **Note**: Because GPL-3.0 dictionaries are bundled in this distribution, the release package is distributed as open-source software in accordance with GPL-3.0 terms.

## 3. ECDICT (English-to-Chinese Dictionary)
- **Project**: https://github.com/skywind3000/ECDICT
- **License**: MIT License
- **Usage**: Compacted core English-Chinese dictionary (`ecdict-core.csv`, 57,841 entries) for instant local word lookup.

## 4. CTranslate2
- **Project**: https://github.com/OpenNMT/CTranslate2
- **License**: MIT License
- **Usage**: High-performance int8 CPU inference engine for offline Neural Machine Translation.

## 5. SentencePiece
- **Project**: https://github.com/google/sentencepiece
- **License**: Apache License 2.0
- **Usage**: Subword tokenizer/detokenizer for offline NMT models.

## 6. Argos Translate / Opus-MT ZH↔EN Models
- **Projects**:
  - Argos Translate (`translate-zh_en-1_9`, `translate-en_zh-1_9`): https://github.com/argosopentech/argos-translate (MIT / CC-BY-4.0)
  - Opus-MT / Tatoeba / OPUS data: https://opus.nlpl.eu/ (CC-BY-4.0)
- **Usage**: Bundled offline Chinese-to-English and English-to-Chinese int8 translation models.

## 7. Python Embeddable Package & NumPy
- **Python**: https://www.python.org/ (PSF License)
- **NumPy**: https://numpy.org/ (BSD 3-Clause License)
- **Usage**: Portable self-contained runtime for the local NMT worker (`python-embed/`).
