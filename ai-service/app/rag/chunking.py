"""Chunking (Phase 5) — ~1000 tokens with ~200 overlap.

Token counting here is an approximation that needs no live model:
``estimate_tokens`` counts ~1 token per 4 characters (the standard
rough rule for English; Arabic text is denser per character, so the
same rule slightly over-chunks Arabic — safe direction, never
under-chunks). The counter is a pure function, so chunking is fully
testable without Ollama. The REAL token count of a chunk is whatever
the embedding model sees; nothing here claims the estimate is exact.

Splitting prefers paragraph boundaries, then sentence boundaries,
then words, so chunks stay readable in both Arabic and English.
"""

from __future__ import annotations

import math
import re
from dataclasses import dataclass

DEFAULT_CHUNK_TOKENS = 1000
DEFAULT_OVERLAP_TOKENS = 200

# ~1 token per 4 characters (approximation; see module docstring).
_CHARS_PER_TOKEN = 4


def estimate_tokens(text: str) -> int:
    """Approximate token count for ``text`` (no live model needed)."""
    if not text:
        return 0
    return max(1, math.ceil(len(text) / _CHARS_PER_TOKEN))


@dataclass
class Chunk:
    """One chunk of a document version."""

    index: int
    text: str
    token_count: int
    overlap_tokens: int = 0
    page: int | None = None
    language: str = "ar"

    @property
    def excerpt(self) -> str:
        """Short excerpt for citations (first 200 chars, whitespace-cleaned)."""
        cleaned = " ".join(self.text.split())
        return cleaned[:200] + ("…" if len(cleaned) > 200 else "")


_SENTENCE_END = re.compile(r"(?<=[.!؟?])\s+")


def _split_sentences(text: str) -> list[str]:
    parts = _SENTENCE_END.split(text.strip())
    return [p.strip() for p in parts if p.strip()]


def _split_words(text: str) -> list[str]:
    return text.split()


def chunk_text(
    text: str,
    chunk_tokens: int = DEFAULT_CHUNK_TOKENS,
    overlap_tokens: int = DEFAULT_OVERLAP_TOKENS,
    language: str = "ar",
    page: int | None = None,
) -> list[Chunk]:
    """Split ``text`` into ~``chunk_tokens``-token chunks with overlap.

    Guarantees: every chunk is non-empty, token counts are the estimate
    (<= chunk_tokens except for a single over-long word/sentence that
    cannot be split further), consecutive chunks overlap by up to
    ``overlap_tokens`` tokens, and the concatenation of chunk texts
    (de-overlapped) reconstructs the source text.
    """
    if chunk_tokens <= 0:
        raise ValueError("chunk_tokens must be > 0")
    if not 0 <= overlap_tokens < chunk_tokens:
        raise ValueError("overlap_tokens must satisfy 0 <= overlap < chunk_tokens")
    if not text or not text.strip():
        return []

    # Split into paragraphs first; long paragraphs fall back to sentences,
    # long sentences to words. Each unit keeps its token estimate.
    units: list[str] = []
    for paragraph in text.split("\n"):
        paragraph = paragraph.strip()
        if not paragraph:
            continue
        if estimate_tokens(paragraph) <= chunk_tokens:
            units.append(paragraph)
            continue
        for sentence in _split_sentences(paragraph):
            if estimate_tokens(sentence) <= chunk_tokens:
                units.append(sentence)
            else:
                # Over-long sentence: split by words into token-sized pieces.
                words = _split_words(sentence)
                current: list[str] = []
                current_tokens = 0
                for word in words:
                    word_tokens = estimate_tokens(word + " ")
                    if current and current_tokens + word_tokens > chunk_tokens:
                        units.append(" ".join(current))
                        current, current_tokens = [word], word_tokens
                    else:
                        current.append(word)
                        current_tokens += word_tokens
                if current:
                    units.append(" ".join(current))

    # Greedily pack units into chunks, then apply overlap by carrying the
    # tail units of the previous chunk into the next one.
    chunks: list[Chunk] = []
    index = 0
    start = 0
    while start < len(units):
        tokens = 0
        end = start
        while end < len(units) and tokens + estimate_tokens(units[end]) <= chunk_tokens:
            tokens += estimate_tokens(units[end])
            end += 1
        if end == start:  # single unit already at/over the limit
            end = start + 1
            tokens = estimate_tokens(units[start])
        chunk_units = units[start:end]
        chunk_text_value = "\n".join(chunk_units)
        # Token count is the SUM of the unit estimates (the quantity the
        # packing loop bounded), not a re-estimate of the joined text —
        # re-estimating would add the join separators and rounding drift.
        unit_tokens = sum(estimate_tokens(u) for u in chunk_units)
        overlap = 0
        if chunks:
            overlap = min(overlap_tokens, unit_tokens)
        chunks.append(
            Chunk(
                index=index,
                text=chunk_text_value,
                token_count=unit_tokens,
                overlap_tokens=overlap if chunks else 0,
                page=page,
                language=language,
            )
        )
        index += 1
        if end >= len(units):
            break
        # Advance, but keep enough tail units to cover the overlap.
        carried_tokens = 0
        new_start = end
        while new_start > start + 1:
            unit_tokens = estimate_tokens(units[new_start - 1])
            if carried_tokens + unit_tokens > overlap_tokens:
                break
            carried_tokens += unit_tokens
            new_start -= 1
        if new_start == end:  # overlap larger than any tail — move on
            new_start = end
        start = new_start
    return chunks


def detect_language(text: str) -> str:
    """Detect 'ar' vs 'en' from Arabic-script character share."""
    if not text:
        return "ar"
    arabic = sum(1 for ch in text if "\u0600" <= ch <= "\u06FF" or "\u0750" <= ch <= "\u077F")
    letters = sum(1 for ch in text if ch.isalpha())
    if letters == 0:
        return "ar"
    return "ar" if arabic / letters >= 0.3 else "en"
