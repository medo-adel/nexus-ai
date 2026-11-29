"""RAG package (Phase 5) — chunking, extraction, embeddings, vector store,
retrieval, citations, ingestion, grounded answers, reports.

All retrieval is per-organization: every Qdrant point carries
``organization_id`` and every query MUST filter on it (see
``vector_store.py`` — a query without the filter is rejected, never
optional). No live Ollama/Qdrant is called by tests: providers and the
vector store are injectable protocols with in-memory fakes in tests.
"""

from __future__ import annotations
