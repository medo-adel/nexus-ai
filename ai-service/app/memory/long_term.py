"""Long-term / episodic / semantic memory (Phase 5).

Records are written to the ``memories`` Qdrant collection (vector) and
to a metadata sink (the .NET side owns the durable ``memories`` SQL
rows; in tests the sink is an in-memory list). Retrieval is always
org-filtered, and user-scope retrieval additionally filters on
``user_id``. A memory is only returned when it is not expired
(see ``retention.py``).
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime

from app.memory.retention import is_expired
from app.rag.embeddings import EmbeddingService
from app.rag.vector_store import MEMORIES_COLLECTION, QdrantVectorStore, VectorPoint

MEMORY_TYPES = ("Conversation", "Working", "LongTerm", "Episodic", "Semantic", "OrgKnowledge")


@dataclass
class MemoryRecord:
    """One long-term memory entry."""

    id: str
    organization_id: str
    memory_type: str
    content_text: str
    user_id: str | None = None
    scope: str = "Organization"
    title: str | None = None
    source_execution_id: str | None = None
    source_document_id: str | None = None
    created_at: datetime | None = None
    last_accessed_at: datetime | None = None

    def __post_init__(self) -> None:
        if self.memory_type not in MEMORY_TYPES:
            raise ValueError(f"Unknown memory type: {self.memory_type!r}")
        if self.scope == "User" and not self.user_id:
            raise ValueError("User-scope memories require user_id.")
        if self.scope == "Organization" and self.user_id is not None:
            raise ValueError("Organization-scope memories must have user_id None.")


class LongTermMemoryStore:
    """Stores / retrieves long-term memories (vector + metadata sink)."""

    def __init__(
        self,
        embeddings: EmbeddingService,
        vector_store: QdrantVectorStore,
        metadata_sink: list[MemoryRecord] | None = None,
    ) -> None:
        self._embeddings = embeddings
        self._store = vector_store
        self._sink: list[MemoryRecord] = metadata_sink if metadata_sink is not None else []

    async def store(self, record: MemoryRecord) -> MemoryRecord:
        """Embed + index a memory. Raises on embedding/indexing failure."""
        vectors = await self._embeddings.embed_texts([record.content_text])
        self._store.upsert(
            MEMORIES_COLLECTION,
            [
                VectorPoint(
                    point_id=record.id,
                    vector=vectors[0],
                    payload={
                        "organization_id": record.organization_id,
                        "memory_type": record.memory_type,
                        "user_id": record.user_id,
                        "scope": record.scope,
                    },
                )
            ],
            record.organization_id,
        )
        self._sink.append(record)
        return record

    async def recall(
        self,
        organization_id: str,
        query: str,
        memory_types: list[str] | None = None,
        user_id: str | None = None,
        top_k: int = 5,
    ) -> list[MemoryRecord]:
        """Recall non-expired memories for an org (optionally one user)."""
        query_vector = await self._embeddings.embed_query(query)
        hits = self._store.search(
            MEMORIES_COLLECTION, query_vector, organization_id, limit=top_k * 2
        )
        by_id = {r.id: r for r in self._sink if r.organization_id == organization_id}
        results: list[MemoryRecord] = []
        for hit in hits:
            record = by_id.get(hit.point_id)
            if record is None:
                continue
            if memory_types and record.memory_type not in memory_types:
                continue
            if user_id is not None and record.scope == "User" and record.user_id != user_id:
                continue
            if is_expired(record.memory_type, record.created_at, record.last_accessed_at):
                continue
            results.append(record)
            if len(results) >= top_k:
                break
        return results

    def expired_records(self, now: datetime | None = None) -> list[MemoryRecord]:
        """Records whose retention deadline has passed (purge candidates)."""
        return [
            r
            for r in self._sink
            if is_expired(r.memory_type, r.created_at, r.last_accessed_at, now)
        ]
