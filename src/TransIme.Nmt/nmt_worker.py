import json
import os
import re
import sys
import ctranslate2
import sentencepiece as spm

# Match whitespace adjacent to CJK characters or fullwidth CJK punctuation, preserving spaces between Latin/ASCII tokens
_CJK_CHAR = r"\u2e80-\u9fff\uf900-\ufaff\u3000-\u303f\uff00-\uffef"
_RE_CJK_SPACE = re.compile(rf"(?<=[{_CJK_CHAR}])\s+|\s+(?=[{_CJK_CHAR}])")
# Split on CJK sentence terminators unconditionally, and on ASCII .!?; only when followed by whitespace
# so URLs (github.com), versions (v0.9.2), decimals (3.14), and filenames (Program.cs) are never broken mid-token.
_RE_SENTENCE_SPLIT = re.compile(r"(?<=[。！？；])\s*|(?<=[.!?;])\s+")


def clean_en2zh_spacing(text: str) -> str:
    return _RE_CJK_SPACE.sub("", text).strip()


def split_line_into_sentences(line: str) -> list[str]:
    stripped = line.strip()
    if not stripped:
        return []
    if len(stripped) <= 80:
        return [stripped]
    parts = [p.strip() for p in _RE_SENTENCE_SPLIT.split(stripped) if p and p.strip()]
    return parts if parts else [stripped]


def find_model_pair(root_dir: str):
    """Locate CTranslate2 model directory (containing model.bin) and sentencepiece.model."""
    model_dir = None
    sp_path = None
    for dirpath, _, filenames in os.walk(root_dir):
        if "model.bin" in filenames and model_dir is None:
            model_dir = dirpath
        if "sentencepiece.model" in filenames and sp_path is None:
            sp_path = os.path.join(dirpath, "sentencepiece.model")
    return model_dir, sp_path


class LazyTranslator:
    def __init__(self, models_root: str):
        self.models_root = models_root
        self.cache = {}

    def _get_pair(self, direction: str):
        if direction in self.cache:
            return self.cache[direction]

        sub = "zh_en" if direction == "zh2en" else "en_zh"
        target_root = os.path.join(self.models_root, sub)
        model_dir, sp_path = find_model_pair(target_root)
        if not model_dir or not sp_path:
            raise FileNotFoundError(f"Offline model files not found under {target_root}")

        sp = spm.SentencePieceProcessor()
        sp.Load(sp_path)
        translator = ctranslate2.Translator(
            model_dir,
            device="cpu",
            compute_type="int8",
            intra_threads=max(2, min(6, os.cpu_count() or 4)),
        )
        self.cache[direction] = (translator, sp)
        return translator, sp

    def translate(self, direction: str, text: str) -> str:
        raw = text.strip()
        if not raw:
            return ""

        translator, sp = self._get_pair(direction)

        # Preserve line breaks and batch-translate multi-sentence paragraphs to prevent 256-token truncation
        raw_lines = raw.splitlines()
        line_segment_indices: list[list[int]] = []
        batch_pieces: list[list[str]] = []

        for raw_line in raw_lines:
            sents = split_line_into_sentences(raw_line)
            indices = []
            for sent in sents:
                pieces = sp.EncodeAsPieces(sent)
                if pieces:
                    indices.append(len(batch_pieces))
                    batch_pieces.append(pieces)
            line_segment_indices.append(indices)

        if not batch_pieces:
            return ""

        results = translator.translate_batch(batch_pieces, beam_size=2, max_decoding_length=256)
        decoded_segments: list[str] = []
        for res in results:
            out_tokens = res.hypotheses[0] if res.hypotheses else []
            seg = sp.DecodePieces(out_tokens).replace("\u2581", " ").strip()
            if direction == "en2zh":
                seg = clean_en2zh_spacing(seg)
            decoded_segments.append(seg)

        joiner = "" if direction == "en2zh" else " "
        out_lines = []
        for indices in line_segment_indices:
            if not indices:
                out_lines.append("")
            else:
                joined = joiner.join(decoded_segments[idx] for idx in indices if decoded_segments[idx])
                if direction == "en2zh":
                    joined = clean_en2zh_spacing(joined)
                out_lines.append(joined)

        return "\n".join(out_lines).strip()


def main():
    sys.stdin.reconfigure(encoding="utf-8")
    sys.stdout.reconfigure(encoding="utf-8")
    models_root = sys.argv[1] if len(sys.argv) > 1 else os.path.join(os.path.dirname(__file__), "nmt-models")
    engine = LazyTranslator(models_root)

    for raw_line in sys.stdin:
        line = raw_line.strip()
        if not line:
            continue
        req_id = 0
        try:
            req = json.loads(line)
            req_id = req.get("id", 0)
            direction = req.get("dir", "zh2en")
            text = req.get("text", "")
            translated = engine.translate(direction, text)
            resp = {"id": req_id, "ok": True, "text": translated}
        except Exception as exc:
            resp = {"id": req_id, "ok": False, "error": str(exc)}

        sys.stdout.write(json.dumps(resp, ensure_ascii=False) + "\n")
        sys.stdout.flush()


if __name__ == "__main__":
    main()
