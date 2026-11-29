"""Knowledge routes (Phase 5) — INTERNAL ONLY (localhost:8000).

The public REST surface for knowledge lives on the .NET API
(contract §10); these routes are the internal AI-service surface
(folder-structure §2, ``app/api/routes/knowledge.py``):

- ``POST /knowledge/ingest`` — run ingestion for one document version
  (called by the ingestion consumer, and directly by .NET for
  diagnostics). Reads the file bytes from the shared knowledge volume
  (``NEXUS_KNOWLEDGE_STORAGE_PATH`` + ``storagePath``), extracts /
  chunks / embeds / indexes, and publishes
  ``document.ingestion.completed`` / ``document.ingestion.failed``.
- ``GET /knowledge/documents/{documentId}/status`` — last known
  ingestion status for a document (in-memory registry, .NET/SQL is
  the system of record).
- ``POST /knowledge/retrieve`` — internal retrieval for diagnostics
  and for the Research node when it runs outside the graph.
- ``GET /knowledge/collections`` — Qdrant schema (ADR-011): collections,
  configured vector size, distance.

No route here accepts a tenant's JWT and none is exposed to browsers.
"""

from __future__ import annotations

import os
from datetime import datetime, timezone

from fastapi import APIRouter, Request
from pydantic import BaseModel, Field

from app.config import get_settings
from app.rag.embeddings import EmbeddingService
from app.rag.ingestion import IngestionError, IngestionPipeline
from app.rag.retrieval import Retriever
from app.rag.vector_store import (
    KNOWLEDGE_COLLECTION,
    MEMORIES_COLLECTION,
    QdrantVectorStore,
)

router = APIRouter(prefix="/knowledge", tags=["knowledge"])

# In-memory ingestion status registry (diagnostics only; .NET/SQL is
# the system of record for document status).
_ingestion_status: dict[str, dict] = {}


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


class IngestRequest(BaseModel):
    """Trigger ingestion for one document version."""

    documentId: str
    organizationId: str
    version: int = 1
    filename: str
    language: str | None = None
    # Relative path under NEXUS_KNOWLEDGE_STORAGE_PATH, e.g.
    # "<orgId>/<documentId>/v1/employee-handbook.pdf".
    storagePath: str | None = None
    chunkTokens: int = 1000
    overlapTokens: int = 200


class RetrieveRequest(BaseModel):
    """Internal retrieval (diagnostics / graph use)."""

    organizationId: str
    query: str
    topK: int = Field(default=5, ge=1, le=20)
    documentIds: list[str] | None = None


def _pipeline(request: Request, ingest: IngestRequest) -> IngestionPipeline:
    settings = get_settings()
    provider = request.app.state.llm_provider_factory()
    embeddings = EmbeddingService(
        provider,
        model=settings.ollama_embedding_model,
        vector_size=settings.qdrant_vector_size,
    )
    store = QdrantVectorStore(url=settings.qdrant_url, vector_size=settings.qdrant_vector_size)
    return IngestionPipeline(
        embeddings, store, chunk_tokens=ingest.chunkTokens, overlap_tokens=ingest.overlapTokens
    )


def _publisher(request: Request):
    return getattr(request.app.state, "runner", None) and request.app.state.runner._publisher


@router.post("/ingest", status_code=202)
async def ingest_document(request: Request, body: IngestRequest) -> dict:
    """Ingest one document version (202: accepted, ingestion runs inline).

    The file bytes come from the shared volume. A missing file is an
    honest ``extraction_failed``, never a fake success.
    """
    settings = get_settings()
    storage_path = body.storagePath
    if not storage_path:
        _ingestion_status[body.documentId] = {
            "status": "failed",
            "error": {"code": "extraction_failed", "message": "No storagePath supplied."},
        }
        return {"documentId": body.documentId, "status": "failed",
                "error": {"code": "extraction_failed", "message": "No storagePath supplied."}}
    full_path = os.path.join(settings.knowledge_storage_path, storage_path)
    if not os.path.isfile(full_path):
        _ingestion_status[body.documentId] = {
            "status": "failed",
            "error": {"code": "extraction_failed", "message": f"File not found: {storage_path}"},
        }
        return {"documentId": body.documentId, "status": "failed",
            "error": {"code": "extraction_failed",
                      "message": f"File not found: {storage_path}"}}
    with open(full_path, "rb") as handle:
        data = handle.read()
    pipeline = _pipeline(request, body)
    try:
        result = await pipeline.ingest(
            organization_id=body.organizationId,
            document_id=body.documentId,
            version=body.version,
            filename=body.filename,
            data=data,
            language=body.language,
        )
    except IngestionError as exc:
        status = {
            "status": "failed",
            "error": {"code": exc.code, "message": str(exc)},
            "version": body.version,
        }
        _ingestion_status[body.documentId] = status
        publisher = _publisher(request)
        if publisher is not None:
            await publisher.publish(
                "document.ingestion.failed",
                {
                    "organizationId": body.organizationId,
                    "data": {
                        "documentId": body.documentId,
                        "version": body.version,
                        "status": "failed",
                        "chunkCount": None,
                        "error": {"code": exc.code, "message": str(exc)},
                    },
                },
            )
        return {"documentId": body.documentId, **status}
    status = {
        "status": "indexed",
        "chunkCount": result.chunk_count,
        "language": result.language,
        "embeddingModel": result.embedding_model,
        "version": body.version,
        "injectionFlags": result.injection_flags,
        "chunks": [
            {
                "id": c.id,
                "chunkIndex": c.chunk.index,
                "tokenCount": c.chunk.token_count,
                "overlapTokens": c.chunk.overlap_tokens,
                "text": c.chunk.text,
            }
            for c in result.chunks
        ],
    }
    _ingestion_status[body.documentId] = status
    publisher = _publisher(request)
    if publisher is not None:
        await publisher.publish(
            "document.ingestion.completed",
            {
                "organizationId": body.organizationId,
                "data": {
                    "documentId": body.documentId,
                    "version": body.version,
                    "status": "indexed",
                    "chunkCount": result.chunk_count,
                    "embeddingModel": result.embedding_model,
                    "chunks": status["chunks"],
                },
            },
        )
    return {"documentId": body.documentId, **status}


@router.get("/documents/{document_id}/status")
async def ingestion_status(document_id: str) -> dict:
    """Last known ingestion status for a document (registry only)."""
    status = _ingestion_status.get(document_id)
    if status is None:
        return {"documentId": document_id, "status": "unknown"}
    return {"documentId": document_id, **status}


@router.post("/retrieve")
async def retrieve(request: Request, body: RetrieveRequest) -> dict:
    """Internal retrieval: org-filtered chunks for a query."""
    if not body.organizationId.strip():
        from fastapi import HTTPException

        raise HTTPException(status_code=422, detail="organizationId is required.")
    settings = get_settings()
    provider = request.app.state.llm_provider_factory()
    embeddings = EmbeddingService(
        provider,
        model=settings.ollama_embedding_model,
        vector_size=settings.qdrant_vector_size,
    )
    store = QdrantVectorStore(url=settings.qdrant_url, vector_size=settings.qdrant_vector_size)
    retriever = Retriever(embeddings, store)
    chunks = await retriever.retrieve(
        organization_id=body.organizationId,
        query=body.query,
        top_k=body.topK,
        document_ids=body.documentIds,
    )
    return {
        "organizationId": body.organizationId,
        "query": body.query,
        "chunks": [
            {
                "chunkId": c.chunk_id,
                "documentId": c.document_id,
                "documentName": c.document_name,
                "documentVersion": c.document_version,
                "chunkIndex": c.chunk_index,
                "score": c.score,
                "text": c.text,
            }
            for c in chunks
        ],
    }


@router.delete("/documents/{document_id}/versions/{version}/points")
async def delete_version_points(
    document_id: str, version: int, organizationId: str
) -> dict:
    """Delete one document version's Qdrant points (superseded version).

    Internal only; called by .NET after a re-upload supersedes a
    version. Org filter mandatory — without ``organizationId`` the
    call is rejected (422).
    """
    if not organizationId:
        from fastapi import HTTPException

        raise HTTPException(status_code=422, detail="organizationId is required.")
    settings = get_settings()
    store = QdrantVectorStore(url=settings.qdrant_url, vector_size=settings.qdrant_vector_size)
    store.delete_version(organizationId, document_id, version)
    return {"documentId": document_id, "version": version, "deleted": True}


@router.get("/collections")
async def collections() -> dict:
    """Qdrant collection schema (ADR-011)."""
    settings = get_settings()
    store = QdrantVectorStore(url=settings.qdrant_url, vector_size=settings.qdrant_vector_size)
    return {
        "vectorSize": settings.qdrant_vector_size,
        "vectorSizeVerified": False,
        "distance": "Cosine",
        "embeddingModel": settings.ollama_embedding_model,
        "collections": [
            store.collection_schema(KNOWLEDGE_COLLECTION),
            store.collection_schema(MEMORIES_COLLECTION),
        ],
    }
