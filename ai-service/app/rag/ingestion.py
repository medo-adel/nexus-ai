"""Ingestion pipeline (Phase 5) — extract → chunk → embed → index.

One document version, one run. Errors carry the contract §10.1 codes
(``extraction_failed``, ``chunking_failed``, ``embedding_failed``,
``indexing_failed``, ``unsupported_content``) so the .NET side can set
the document status and the event payload without re-interpreting
exceptions.

Idempotency: re-running ingestion for the same (document, version)
upserts the same Qdrant point ids (chunk row GUIDs) — no duplicates.
Superseded versions are NOT deleted here; the .NET side deletes old
points when a version is superseded (retention §4: 90 days) — the
pipeline only ever indexes the version it was given.

Prompt-injection: extracted text is scanned for instruction-like
content; flags are recorded on the result (and published in the
completed event) but never change the pipeline's behaviour — a
malicious document cannot make ingestion skip, approve, or send
anything.
"""

from __future__ import annotations

import uuid
from dataclasses import dataclass, field

from app.rag.chunking import Chunk, chunk_text, detect_language
from app.rag.embeddings import EmbeddingError, EmbeddingService
from app.rag.extraction import ExtractionError, extract_text, validate_upload
from app.rag.vector_store import (
    KNOWLEDGE_COLLECTION,
    QdrantVectorStore,
    VectorPoint,
    VectorStoreError,
)
from app.security.injection import scan_for_instructions


class IngestionError(Exception):
    """Ingestion failed; ``code`` is a contract §10.1 error code."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


@dataclass
class IngestedChunk:
    """One chunk produced by ingestion (row id = future Qdrant point id)."""

    id: str
    chunk: Chunk
    vector: list[float]


@dataclass
class IngestionResult:
    """Outcome of one ingestion run."""

    document_id: str
    version: int
    organization_id: str
    chunk_count: int
    language: str
    embedding_model: str
    chunks: list[IngestedChunk] = field(default_factory=list)
    injection_flags: list[str] = field(default_factory=list)
    chunking_tokens: int = 1000
    chunking_overlap: int = 200


class IngestionPipeline:
    """Runs ingestion for one document version."""

    def __init__(
        self,
        embeddings: EmbeddingService,
        vector_store: QdrantVectorStore,
        chunk_tokens: int = 1000,
        overlap_tokens: int = 200,
    ) -> None:
        self._embeddings = embeddings
        self._store = vector_store
        self.chunk_tokens = chunk_tokens
        self.overlap_tokens = overlap_tokens

    async def ingest(
        self,
        *,
        organization_id: str,
        document_id: str,
        version: int,
        filename: str,
        data: bytes,
        language: str | None = None,
    ) -> IngestionResult:
        """Ingest raw file bytes. Raises IngestionError with a contract code."""
        if not organization_id:
            raise IngestionError("indexing_failed", "organization_id is required for ingestion.")
        try:
            file_type = validate_upload(filename, len(data))
        except ExtractionError as exc:
            raise IngestionError(exc.code, str(exc)) from exc
        try:
            extracted = extract_text(data, file_type)
        except ExtractionError as exc:
            raise IngestionError(exc.code, str(exc)) from exc

        detected_language = language or detect_language(extracted.text)
        injection_flags = sorted(set(scan_for_instructions(extracted.text)))
        try:
            chunks = chunk_text(
                extracted.text,
                chunk_tokens=self.chunk_tokens,
                overlap_tokens=self.overlap_tokens,
                language=detected_language,
            )
        except ValueError as exc:
            raise IngestionError("chunking_failed", str(exc)) from exc
        if not chunks:
            raise IngestionError(
                "extraction_failed", "No chunks could be produced from the document."
            )

        try:
            vectors = await self._embeddings.embed_texts([c.text for c in chunks])
        except EmbeddingError as exc:
            raise IngestionError(exc.code, str(exc)) from exc

        ingested: list[IngestedChunk] = []
        points: list[VectorPoint] = []
        for chunk in chunks:
            chunk_id = str(uuid.uuid4())
            ingested.append(IngestedChunk(id=chunk_id, chunk=chunk, vector=vectors[chunk.index]))
            points.append(
                VectorPoint(
                    point_id=chunk_id,
                    vector=vectors[chunk.index],
                    payload={
                        "organization_id": organization_id,
                        "document_id": document_id,
                        "document_name": filename,
                        "chunk_id": chunk_id,
                        "document_version": version,
                        "language": detected_language,
                        "chunk_index": chunk.index,
                        "excerpt": chunk.excerpt,
                        # Full chunk text in the payload: retrieval is
                        # self-contained (the AI service has no SQL access
                        # to the chunk rows); SQL remains the source of
                        # truth for citation audit.
                        "text": chunk.text,
                    },
                )
            )
        try:
            self._store.upsert(KNOWLEDGE_COLLECTION, points, organization_id)
        except VectorStoreError as exc:
            raise IngestionError(exc.code, str(exc)) from exc

        return IngestionResult(
            document_id=document_id,
            version=version,
            organization_id=organization_id,
            chunk_count=len(ingested),
            language=detected_language,
            embedding_model=self._embeddings.model,
            chunks=ingested,
            injection_flags=injection_flags,
            chunking_tokens=self.chunk_tokens,
            chunking_overlap=self.overlap_tokens,
        )
