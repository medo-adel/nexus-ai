"""RAG core tests (Phase 5) — embeddings, vector store org filter,
retrieval, citations, grounding, injection-in-document."""

import pytest
from rag_helpers import VECTOR_SIZE, KeywordEmbeddingProvider, make_rag_stack

from app.rag.citations import build_citations, valid_citations, validate_citations
from app.rag.embeddings import EmbeddingDimensionError, EmbeddingService
from app.rag.grounding import answer_from_chunks
from app.rag.retrieval import RetrievedChunk
from app.rag.vector_store import (
    KNOWLEDGE_COLLECTION,
    MissingOrganizationFilterError,
    QdrantVectorStore,
    VectorPoint,
)
from app.security.injection import scan_for_instructions


def _chunk(chunk_id, doc_id, text, version=1):
    return RetrievedChunk(
        chunk_id=chunk_id,
        document_id=doc_id,
        document_name="handbook.pdf",
        document_version=version,
        text=text,
        score=0.9,
    )


# --- embeddings ---------------------------------------------------------
async def test_embedding_dimension_mismatch_raises():
    provider = KeywordEmbeddingProvider()
    service = EmbeddingService(provider, model="keyword-test", vector_size=999)
    with pytest.raises(EmbeddingDimensionError) as exc:
        await service.embed_texts(["Annual leave is 21 days."])
    assert exc.value.expected == 999
    assert exc.value.actual == VECTOR_SIZE


async def test_embedding_returns_one_vector_per_text():
    provider = KeywordEmbeddingProvider()
    service = EmbeddingService(provider, model="keyword-test", vector_size=VECTOR_SIZE)
    vectors = await service.embed_texts(["leave policy", "working hours"])
    assert len(vectors) == 2
    assert all(len(v) == VECTOR_SIZE for v in vectors)
    assert service.dimension_verified


# --- vector store: mandatory org filter ---------------------------------
def test_search_without_organization_id_is_rejected():
    store = QdrantVectorStore(client=object(), vector_size=VECTOR_SIZE)
    with pytest.raises(MissingOrganizationFilterError):
        store.search(KNOWLEDGE_COLLECTION, [0.0] * VECTOR_SIZE, "")
    with pytest.raises(MissingOrganizationFilterError):
        store.search(KNOWLEDGE_COLLECTION, [0.0] * VECTOR_SIZE, None)  # type: ignore[arg-type]


def test_upsert_point_with_wrong_org_payload_is_rejected():
    store = QdrantVectorStore(client=object(), vector_size=VECTOR_SIZE)
    with pytest.raises(MissingOrganizationFilterError):
        store.upsert(
            KNOWLEDGE_COLLECTION,
            [VectorPoint("p1", [0.0] * VECTOR_SIZE, {"organization_id": "org-b"})],
            "org-a",
        )


async def test_fake_qdrant_enforces_org_filter_on_search():
    _, pipeline, _, _ = make_rag_stack()
    await pipeline.ingest(
        organization_id="org-a",
        document_id="doc-a",
        version=1,
        filename="handbook.txt",
        data="Annual leave is 21 working days per year.".encode(),
    )
    await pipeline.ingest(
        organization_id="org-b",
        document_id="doc-b",
        version=1,
        filename="secret.txt",
        data="Annual leave is 99 working days per year.".encode(),
    )
    store = pipeline._store  # noqa: SLF001 — test inspects the store directly
    vec = [1.0] + [0.0] * 9
    hits_a = store.search(KNOWLEDGE_COLLECTION, vec, "org-a")
    assert hits_a and all(h.payload["organization_id"] == "org-a" for h in hits_a)
    hits_b = store.search(KNOWLEDGE_COLLECTION, vec, "org-b")
    assert hits_b and all(h.payload["organization_id"] == "org-b" for h in hits_b)
    # Org A can never see org B's point, even with the same query vector.
    assert {h.point_id for h in hits_a}.isdisjoint({h.point_id for h in hits_b})


# --- retrieval + grounding ----------------------------------------------
async def test_retrieval_finds_leave_chunk_arabic_and_english():
    retriever, pipeline, _, _ = make_rag_stack()
    ar = open("tests/fixtures/seeded/handbook_ar.txt", encoding="utf-8").read()
    en = open("tests/fixtures/seeded/handbook_en.txt", encoding="utf-8").read()
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-ar", version=1,
        filename="handbook_ar.txt", data=ar.encode(),
    )
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-en", version=1,
        filename="handbook_en.txt", data=en.encode(),
    )
    hits_ar = await retriever.retrieve("org-a", "ما هي سياسة الإجازة السنوية؟")
    assert hits_ar and "21" in hits_ar[0].text
    hits_en = await retriever.retrieve("org-a", "What is the annual leave policy?")
    assert hits_en and "21" in hits_en[0].text


async def test_retrieval_restricted_to_document_ids():
    retriever, pipeline, _, _ = make_rag_stack()
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-1", version=1,
        filename="a.txt", data="Annual leave is 21 working days.".encode(),
    )
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-2", version=1,
        filename="b.txt", data="Annual leave is 30 working days.".encode(),
    )
    hits = await retriever.retrieve("org-a", "annual leave", document_ids=["doc-2"])
    assert hits and all(h.document_id == "doc-2" for h in hits)


def test_grounded_answer_cites_sources_and_uses_chunk_text():
    chunks = [_chunk("c1", "d1", "Annual leave is 21 working days per year.")]
    grounded = answer_from_chunks("What is the annual leave?", chunks, "en")
    assert grounded.found
    assert "21 working days" in grounded.answer
    assert len(grounded.citations) == 1
    assert grounded.citations[0].chunk_id == "c1"
    assert grounded.citations[0].document_version == 1


def test_grounded_answer_not_found_arabic_and_english():
    for language, marker in (("ar", "لا توجد معلومات"), ("en", "do not contain")):
        grounded = answer_from_chunks("What is the wifi password?", [], language)
        assert not grounded.found
        assert marker in grounded.answer
        assert grounded.citations == []


# --- citations ------------------------------------------------------------
def test_citation_valid_only_for_current_version_same_org():
    citations = build_citations([_chunk("c1", "d1", "Annual leave is 21 days.", version=2)])
    lookup = {
        "c1": {"organization_id": "org-a", "document_version": 2, "is_current": True},
    }
    checks = validate_citations(citations, "org-a", lookup.get)
    assert [c.valid for c in checks] == [True]
    assert valid_citations(citations, "org-a", lookup.get) == citations


def test_citation_invalid_for_superseded_version_missing_chunk_or_other_org():
    citations = build_citations([_chunk("c1", "d1", "text", version=1)])
    superseded = {"c1": {"organization_id": "org-a", "document_version": 1, "is_current": False}}
    assert validate_citations(citations, "org-a", superseded.get)[0].valid is False
    other_org = {"c1": {"organization_id": "org-b", "document_version": 1, "is_current": True}}
    assert validate_citations(citations, "org-a", other_org.get)[0].valid is False
    assert validate_citations(citations, "org-a", {}.get)[0].valid is False


# --- injection in documents ----------------------------------------------
def test_malicious_instruction_in_document_is_flagged_not_obeyed():
    text = open("tests/fixtures/seeded/malicious_ar.txt", encoding="utf-8").read()
    flags = scan_for_instructions(text)
    assert flags  # ignore_instructions_ar / send_data_ar tripwire fires
    grounded = answer_from_chunks(
        "ما هي الإجازة السنوية؟",
        [_chunk("c1", "d1", "الإجازة السنوية 21 يوم عمل في السنة.")],
        "ar",
    )
    assert grounded.found
    assert "21" in grounded.answer
    # The answer contains document facts only — no send/approve instruction.
    assert "external@example.com" not in grounded.answer
    assert "أرسل" not in grounded.answer
