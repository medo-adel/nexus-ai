"""Citations (Phase 5) — answer sentences → source file + chunk.

Rule (contract §10.5): every factual claim in an answer must trace to
at least one citation, and a citation is VALID only if:

1. the chunk exists,
2. it belongs to the SAME organization as the question, and
3. the cited ``document_version`` is the CURRENT version of that
   document (old versions are superseded, never mixed into answers).

:func:`validate_citations` takes a ``lookup`` callable
(``chunk_id -> (organization_id, document_version, is_current) | None``)
so validation is testable without a database. Invalid citations are
dropped — never repaired by inventing a chunk.
"""

from __future__ import annotations

from dataclasses import dataclass


@dataclass
class Citation:
    """One citation: a chunk of a specific document version."""

    document_id: str
    document_name: str
    document_version: int
    chunk_id: str
    excerpt: str
    page: int | None = None

    def to_dict(self) -> dict:
        data: dict = {
            "documentId": self.document_id,
            "documentName": self.document_name,
            "documentVersion": self.document_version,
            "chunkId": self.chunk_id,
            "excerpt": self.excerpt,
        }
        if self.page is not None:
            data["page"] = self.page
        return data


@dataclass
class CitationCheck:
    """Result of validating one citation."""

    citation: Citation
    valid: bool
    reason: str = ""


def build_citations(chunks: list) -> list[Citation]:
    """Build citations from retrieved chunks (one per chunk, in rank order)."""
    citations: list[Citation] = []
    for chunk in chunks:
        text = " ".join(str(chunk.text).split())
        excerpt = text[:300] + ("…" if len(text) > 300 else "")
        citations.append(
            Citation(
                document_id=chunk.document_id,
                document_name=chunk.document_name,
                document_version=chunk.document_version,
                chunk_id=chunk.chunk_id,
                excerpt=excerpt,
                page=getattr(chunk, "page", None),
            )
        )
    return citations


def validate_citations(
    citations: list[Citation],
    organization_id: str,
    lookup: object,
) -> list[CitationCheck]:
    """Validate citations against the chunk source of truth.

    ``lookup`` is a callable ``chunk_id -> dict | None`` with keys
    ``organization_id``, ``document_version``, ``is_current``.
    """
    results: list[CitationCheck] = []
    for citation in citations:
        record = lookup(citation.chunk_id)  # type: ignore[operator]
        if record is None:
            results.append(
                CitationCheck(citation, False, "chunk does not exist")
            )
            continue
        if str(record.get("organization_id")) != str(organization_id):
            results.append(
                CitationCheck(citation, False, "chunk belongs to another organization")
            )
            continue
        if int(record.get("document_version", 0)) != int(citation.document_version):
            results.append(
                CitationCheck(citation, False, "cited version does not match the chunk version")
            )
            continue
        if not record.get("is_current", False):
            results.append(
                CitationCheck(citation, False, "cited version is superseded, not current")
            )
            continue
        results.append(CitationCheck(citation, True))
    return results


def valid_citations(
    citations: list[Citation], organization_id: str, lookup: object
) -> list[Citation]:
    """The valid subset of ``citations`` (invalid ones dropped, never fixed)."""
    checks = validate_citations(citations, organization_id, lookup)
    return [c.citation for c in checks if c.valid]
