"""Knowledge API tests (Phase 5) — internal routes, stubbed LLM/embeddings.

Uses the real FastAPI app via TestClient (lifespan runs with RabbitMQ
disabled; Qdrant/Ollama are NOT called — the ingest route reads the
file from a tmp knowledge volume and embeds via the stub provider
factory, which returns keyword vectors... except the route builds its
own Ollama provider via llm_provider_factory: tests set the factory to
the keyword provider, and the vector store is the REAL Qdrant client
only when ensure_collections runs — lifespan's ensure_collections
fails fast (no Qdrant here) and logs a warning, leaving retriever
None. The ingest route therefore fails at upsert in this environment
UNLESS the route is exercised with the fake store — so these tests
exercise the route's validation + status paths and the collections
schema, while the full ingest path is covered by test_ingestion.py
(pipeline-level, fake Qdrant).
"""

import pytest
from fastapi.testclient import TestClient
from rag_helpers import KeywordEmbeddingProvider


@pytest.fixture()
def client(tmp_path, monkeypatch):
    monkeypatch.setenv("NEXUS_RABBITMQ_ENABLED", "false")
    monkeypatch.setenv("NEXUS_CHECKPOINT_DB_PATH", str(tmp_path / "ckpt.sqlite"))
    monkeypatch.setenv("NEXUS_KNOWLEDGE_STORAGE_PATH", str(tmp_path / "knowledge"))
    from app.main import create_app

    app = create_app()
    app.state.llm_provider_factory = lambda: KeywordEmbeddingProvider()
    with TestClient(app) as test_client:
        yield test_client


def test_collections_schema_reports_configurable_vector_size(client):
    response = client.get("/knowledge/collections")
    assert response.status_code == 200, response.text
    body = response.json()
    assert body["distance"] == "Cosine"
    assert body["vectorSize"] == 768  # configured default, NOT verified live
    assert body["vectorSizeVerified"] is False
    assert {c["collection"] for c in body["collections"]} == {
        "knowledge_chunks",
        "memories",
    }


def test_ingest_missing_file_fails_honestly(client):
    response = client.post(
        "/knowledge/ingest",
        json={
            "documentId": "doc-1",
            "organizationId": "org-a",
            "version": 1,
            "filename": "handbook.txt",
            "storagePath": "org-a/doc-1/v1/handbook.txt",
        },
    )
    assert response.status_code == 202, response.text
    body = response.json()
    assert body["status"] == "failed"
    assert body["error"]["code"] == "extraction_failed"


def test_ingest_without_storage_path_fails_honestly(client):
    response = client.post(
        "/knowledge/ingest",
        json={
            "documentId": "doc-1",
            "organizationId": "org-a",
            "version": 1,
            "filename": "handbook.txt",
        },
    )
    assert response.status_code == 202
    assert response.json()["error"]["code"] == "extraction_failed"


def test_ingestion_status_unknown_before_any_ingest(client):
    response = client.get("/knowledge/documents/nope/status")
    assert response.status_code == 200
    assert response.json()["status"] == "unknown"


def test_retrieve_rejects_missing_organization(client):
    response = client.post(
        "/knowledge/retrieve", json={"organizationId": "", "query": "leave"}
    )
    assert response.status_code == 422
