"""Grounded answers (Phase 5).

The Research agent answers ONLY from retrieved chunks:

- No retrieved chunks → the answer says so, in the question's
  language (Arabic: "لا توجد معلومات في المستندات…" / English:
  "The documents do not contain…"). It never invents an answer.
- Chunks found → an extractive answer: sentences taken verbatim from
  the chunk excerpts, each tied to its citation. The LLM may rephrase,
  but the Research node validates the LLM's citations against the
  retrieved chunk ids and falls back to this extractive answer when
  the LLM's citations do not resolve (see ``app/agents/research.py``).

Ingested text is untrusted data: chunks are sanitised (delimited +
instruction-scanned) before they reach any prompt, and a flagged chunk
is still usable as evidence — the flag is recorded, the instruction
inside it is never obeyed.
"""

from __future__ import annotations

import re
from dataclasses import dataclass, field

from app.rag.citations import Citation, build_citations
from app.rag.retrieval import RetrievedChunk
from app.security.injection import sanitize_tool_output

NOT_FOUND_AR = (
    "لا توجد معلومات في مستندات المنظمة تجيب عن هذا السؤال. "
    "جرّب إعادة صياغة السؤال أو رفع مستندات تتضمن الإجابة."
)
NOT_FOUND_EN = (
    "The organization's documents do not contain information that answers "
    "this question. Try rephrasing the question or uploading documents "
    "that contain the answer."
)


@dataclass
class GroundedAnswer:
    """An answer grounded in retrieved chunks (or an honest not-found)."""

    answer: str
    language: str
    citations: list[Citation] = field(default_factory=list)
    found: bool = False
    injection_flags: list[str] = field(default_factory=list)
    sources_used: list[str] = field(default_factory=list)


def _sentences(text: str) -> list[str]:
    parts = re.split(r"(?<=[.!؟?])\s+", text.strip())
    return [p.strip() for p in parts if p.strip()]


def answer_from_chunks(
    question: str, chunks: list[RetrievedChunk], language: str
) -> GroundedAnswer:
    """Compose an extractive grounded answer from retrieved chunks."""
    language = language if language in ("ar", "en") else "ar"
    if not chunks:
        return GroundedAnswer(
            answer=NOT_FOUND_AR if language == "ar" else NOT_FOUND_EN,
            language=language,
            found=False,
        )
    citations = build_citations(chunks)
    flags: list[str] = []
    sentences: list[str] = []
    for chunk in chunks:
        sanitized = sanitize_tool_output(chunk.text, source=f"chunk:{chunk.chunk_id}")
        flags.extend(sanitized.flags)
        for sentence in _sentences(chunk.text):
            if sentence not in sentences:
                sentences.append(sentence)
            if len(sentences) >= 6:
                break
        if len(sentences) >= 6:
            break
    if language == "ar":
        intro = "وفقًا لمستندات المنظمة:"
    else:
        intro = "According to the organization's documents:"
    answer = intro + "\n" + "\n".join(f"- {s}" for s in sentences)
    sources = sorted({c.document_name for c in citations if c.document_name})
    return GroundedAnswer(
        answer=answer,
        language=language,
        citations=citations,
        found=True,
        injection_flags=sorted(set(flags)),
        sources_used=sources,
    )


def validate_llm_citations(
    claimed_chunk_ids: list[str], retrieved_chunk_ids: set[str]
) -> tuple[list[str], list[str]]:
    """Split claimed citation chunk ids into (valid, invented).

    A claimed citation is valid only if it names a chunk that was
    actually retrieved for this question in this organization.
    """
    valid = [c for c in claimed_chunk_ids if c in retrieved_chunk_ids]
    invented = [c for c in claimed_chunk_ids if c not in retrieved_chunk_ids]
    return valid, invented
