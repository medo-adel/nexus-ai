"""Retrieval (Phase 5) — per-org filtered search + relevance + re-ranking.

Flow: embed the query → Qdrant search (org filter mandatory, see
``vector_store``) → drop hits below the relevance threshold → re-rank
by (cosine score, keyword overlap with the query) → return the top-k.

Re-ranking is deliberately simple and deterministic: cosine score
first, then the share of query keywords present in the chunk text.
It is a tie-breaker, not a second model — no live call is made here.
"""

from __future__ import annotations

import re
from dataclasses import dataclass

from app.rag.embeddings import EmbeddingService
from app.rag.vector_store import KNOWLEDGE_COLLECTION, QdrantVectorStore, SearchHit

DEFAULT_TOP_K = 5
# Minimal cosine floor: a hit scoring below this is not evidence at all
# (e.g. a zero-overlap query). It is a floor, not a quality gate —
# real nomic-embed-text similarities for unrelated text are usually
# well above it; the grounded-answer path treats "no hit above the
# floor" as "not in the documents".
DEFAULT_RELEVANCE_THRESHOLD = 0.05
_ARABIC_STOPWORDS = {
    "ما", "هو", "هي", "في", "من", "إلى", "على", "عن", "أن", "إن", "لا", "لم",
    "هل", "كيف", "كم", "متى", "أين", "التي", "الذي", "هذا", "هذه", "ذلك",
}
_ENGLISH_STOPWORDS = {
    "what", "is", "are", "the", "a", "an", "in", "on", "of", "to", "for",
    "how", "many", "much", "does", "do", "is", "it", "this", "that",
}


@dataclass
class RetrievedChunk:
    """One retrieved chunk, ready for citation."""

    chunk_id: str
    document_id: str
    document_name: str
    document_version: int
    text: str
    score: float
    chunk_index: int = 0
    language: str = "ar"
    page: int | None = None
    keyword_overlap: float = 0.0


def query_keywords(query: str) -> list[str]:
    """Keywords of a query (lower-cased words minus stopwords, length >= 2)."""
    words = re.findall(r"[\w\u0600-\u06FF]+", query.lower())
    stop = _ARABIC_STOPWORDS | _ENGLISH_STOPWORDS
    return [w for w in words if len(w) >= 2 and w not in stop]


def keyword_overlap(query: str, text: str) -> float:
    """Share of query keywords present in ``text`` (0..1)."""
    keywords = query_keywords(query)
    if not keywords:
        return 0.0
    lowered = text.lower()
    hits = sum(1 for kw in keywords if kw in lowered)
    return hits / len(keywords)


class Retriever:
    """Retrieves grounded chunks for one organization."""

    def __init__(
        self,
        embeddings: EmbeddingService,
        vector_store: QdrantVectorStore,
        relevance_threshold: float = DEFAULT_RELEVANCE_THRESHOLD,
    ) -> None:
        self._embeddings = embeddings
        self._store = vector_store
        self.relevance_threshold = relevance_threshold

    async def retrieve(
        self,
        organization_id: str,
        query: str,
        top_k: int = DEFAULT_TOP_K,
        document_ids: list[str] | None = None,
        document_names: dict[str, str] | None = None,
        chunk_texts: dict[str, str] | None = None,
    ) -> list[RetrievedChunk]:
        """Retrieve up to ``top_k`` chunks for ``organization_id``.

        ``document_ids`` restricts retrieval to those documents (ask
        §10.5); ``chunk_texts`` maps chunk id → text (the SQL source of
        truth — Qdrant holds vectors, not text). When ``chunk_texts`` is
        absent, the payload excerpt is used as the text.
        """
        query_vector = await self._embeddings.embed_query(query)
        hits = await self._search_hits(organization_id, query_vector, top_k, document_ids)
        chunks: list[RetrievedChunk] = []
        for hit in hits:
            if hit.score < self.relevance_threshold:
                continue
            payload = hit.payload
            chunk_id = str(payload.get("chunk_id") or hit.point_id)
            text = (chunk_texts or {}).get(chunk_id) or str(
                payload.get("text") or payload.get("excerpt", "")
            )
            chunks.append(
                RetrievedChunk(
                    chunk_id=chunk_id,
                    document_id=str(payload.get("document_id", "")),
                    document_name=(document_names or {}).get(
                        str(payload.get("document_id", "")), str(payload.get("document_name", ""))
                    ),
                    document_version=int(payload.get("document_version", 1)),
                    text=text,
                    score=hit.score,
                    chunk_index=int(payload.get("chunk_index", 0)),
                    language=str(payload.get("language", "ar")),
                    page=payload.get("page"),
                    keyword_overlap=keyword_overlap(query, text),
                )
            )
        # Re-rank: cosine first, keyword overlap breaks ties.
        chunks.sort(key=lambda c: (c.score, c.keyword_overlap), reverse=True)
        return chunks[: max(1, min(top_k, 20))]

    async def _search_hits(
        self,
        organization_id: str,
        query_vector: list[float],
        top_k: int,
        document_ids: list[str] | None,
    ) -> list[SearchHit]:
        if document_ids:
            hits: list[SearchHit] = []
            for document_id in document_ids:
                hits.extend(
                    self._store.search(
                        KNOWLEDGE_COLLECTION,
                        query_vector,
                        organization_id,
                        limit=top_k,
                        extra_filter={"document_id": document_id},
                    )
                )
            hits.sort(key=lambda h: h.score, reverse=True)
            return hits[:top_k]
        return self._store.search(
            KNOWLEDGE_COLLECTION, query_vector, organization_id, limit=top_k
        )
