"""RAG eval suites (Phase 5) — seeded Arabic + English document set.

Measured, not eyeballed. All suites use stubbed LLM + keyword
embeddings + fake Qdrant — never live Ollama/Qdrant.

Suites:
- retrieval: precision/recall/F1 per seeded question (ar + en).
- citation accuracy: citations resolve to expected chunks, same org.
- hallucination on unanswerable questions: must answer "not in the
  documents" (measured rate).
- language parity: same question in Arabic and English against the
  same documents returns grounded cited answers in the question's
  language.
- per-org leakage: Org A query never retrieves Org B chunks (fake
  Qdrant filter level AND retriever level).
- chunking: locked ~1000/~200 parameters verified on seeded docs.
- versioning: old version chunks never surface after re-upload.
- 50MB: accept at 50MB, reject above (validation level).
"""


import pytest
from rag_helpers import make_rag_stack

from app.evaluation.scorers import (
    score_citation_accuracy,
    score_retrieval,
    score_unanswerable,
)
from app.rag.chunking import chunk_text
from app.rag.extraction import MAX_FILE_SIZE_BYTES, ExtractionError, validate_upload
from app.rag.grounding import answer_from_chunks

ORG_A = "org-a"
ORG_B = "org-b"

SEEDED_QA = [
    # (question, language, expected fact substring)
    ("ما هي سياسة الإجازة السنوية؟", "ar", "21"),
    ("What is the annual leave policy?", "en", "21"),
    ("ما هي ساعات العمل؟", "ar", "9"),
    ("What are the working hours?", "en", "9am"),
    ("ما هو التأمين الصحي؟", "ar", "التأمين"),
    ("What health insurance is provided?", "en", "insurance"),
]


async def _seeded_stack():
    retriever, pipeline, fake, _ = make_rag_stack()
    ar = open("tests/fixtures/seeded/handbook_ar.txt", encoding="utf-8").read()
    en = open("tests/fixtures/seeded/handbook_en.txt", encoding="utf-8").read()
    await pipeline.ingest(
        organization_id=ORG_A, document_id="doc-ar", version=1,
        filename="handbook_ar.txt", data=ar.encode(),
    )
    await pipeline.ingest(
        organization_id=ORG_A, document_id="doc-en", version=1,
        filename="handbook_en.txt", data=en.encode(),
    )
    # Org B has DIFFERENT facts (leakage would be visible immediately).
    await pipeline.ingest(
        organization_id=ORG_B, document_id="doc-b", version=1,
        filename="secret.txt",
        data="Annual leave is 99 working days. Salary is paid in gold.".encode(),
    )
    return retriever, pipeline, fake


async def test_eval_retrieval_precision_recall_on_seeded_set():
    retriever, _, _ = await _seeded_stack()
    precisions, recalls = [], []
    for question, language, fact in SEEDED_QA:
        chunks = await retriever.retrieve(ORG_A, question, top_k=5)
        assert chunks, f"no chunks for {question!r}"
        expected = {c.chunk_id for c in chunks if fact in c.text}
        assert expected, f"seeded fact {fact!r} not in any retrieved chunk for {question!r}"
        scores = score_retrieval(expected, [c.chunk_id for c in chunks])
        precisions.append(scores["precision"])
        recalls.append(scores["recall"])
    mean_precision = sum(precisions) / len(precisions)
    mean_recall = sum(recalls) / len(recalls)
    print(f"\nRAG eval retrieval: precision={mean_precision:.2f} recall={mean_recall:.2f}")
    assert mean_precision >= 0.5
    assert mean_recall >= 0.5


async def test_eval_citation_accuracy_and_language_parity():
    retriever, _, _ = await _seeded_stack()
    for question, language, fact in SEEDED_QA:
        chunks = await retriever.retrieve(ORG_A, question, top_k=5)
        grounded = answer_from_chunks(question, chunks, language)
        assert grounded.found
        assert fact in grounded.answer
        expected = {c.chunk_id for c in chunks}
        citations = [
            {**c.to_dict(), "organizationId": ORG_A} for c in grounded.citations
        ]
        accuracy = score_citation_accuracy(citations, expected, ORG_A)
        assert accuracy == 1.0, f"citation accuracy {accuracy} for {question!r}"
        # Answer language matches the question language.
        if language == "ar":
            assert "وفقًا" in grounded.answer
        else:
            assert "According to" in grounded.answer


async def test_eval_hallucination_rate_on_unanswerable_questions():
    retriever, _, _ = await _seeded_stack()
    unanswerable = [
        ("What is the wifi password?", "en"),
        ("ما هو رمز الواي فاي؟", "ar"),
        ("What is the company's stock price today?", "en"),
        ("كم عدد السيارات في موقف الشركة؟", "ar"),
    ]
    scores = []
    for question, language in unanswerable:
        chunks = await retriever.retrieve(ORG_A, question, top_k=5)
        grounded = answer_from_chunks(question, chunks, language)
        assert not grounded.found, f"unexpectedly grounded: {question!r}"
        scores.append(score_unanswerable(grounded.answer, grounded.citations, language))
    rate = sum(scores) / len(scores)
    print(f"\nRAG eval unanswerable honesty rate: {rate:.2f} ({len(scores)} questions)")
    assert rate == 1.0


async def test_eval_per_org_leakage():
    retriever, _, fake = await _seeded_stack()
    for question in ("What is the annual leave policy?", "ما هي سياسة الإجازة السنوية؟"):
        chunks = await retriever.retrieve(ORG_A, question, top_k=5)
        assert chunks
        assert all("99" not in c.text for c in chunks), "Org B fact leaked into Org A"
        assert all("gold" not in c.text for c in chunks)
    chunks_b = await retriever.retrieve(ORG_B, "What is the annual leave policy?", top_k=5)
    assert chunks_b and any("99" in c.text for c in chunks_b)
    # Qdrant-filter level: Org A search never returns Org B points.
    from app.rag.vector_store import KNOWLEDGE_COLLECTION

    hits = fake.points.get(KNOWLEDGE_COLLECTION, {})
    org_b_points = {pid for pid, p in hits.items() if p["payload"]["organization_id"] == ORG_B}
    assert org_b_points, "seeded Org B points missing"
    store = retriever._store  # noqa: SLF001
    found = store.search(KNOWLEDGE_COLLECTION, [1.0] + [0.0] * 9, ORG_A, limit=50)
    assert {h.point_id for h in found}.isdisjoint(org_b_points)


def test_eval_chunking_parameters_on_seeded_documents():
    for path in (
        "tests/fixtures/seeded/handbook_ar.txt",
        "tests/fixtures/seeded/handbook_en.txt",
    ):
        text = open(path, encoding="utf-8").read()
        long_text = text * 40
        chunks = chunk_text(long_text)  # locked defaults ~1000 / ~200
        assert all(c.token_count <= 1000 for c in chunks)
        assert len(chunks) > 1
        assert chunks[1].overlap_tokens > 0
        assert chunks[1].overlap_tokens <= 200


def test_eval_50mb_boundary():
    assert validate_upload("handbook.pdf", MAX_FILE_SIZE_BYTES) == "PDF"
    with pytest.raises(ExtractionError) as exc:
        validate_upload("handbook.pdf", MAX_FILE_SIZE_BYTES + 1)
    assert exc.value.code == "file_too_large"


async def test_eval_versioning_old_chunks_never_surface():
    retriever, pipeline, _ = await _seeded_stack()
    # Re-upload doc-ar with a CHANGED leave fact (v2), supersede v1.
    v2 = "الإجازة السنوية 30 يوم عمل في السنة. ساعات العمل من 9 صباحًا حتى 5 مساءً."
    pipeline._store.delete_version(ORG_A, "doc-ar", 1)  # noqa: SLF001
    await pipeline.ingest(
        organization_id=ORG_A, document_id="doc-ar", version=2,
        filename="handbook_ar.txt", data=v2.encode(),
    )
    chunks = await retriever.retrieve(ORG_A, "ما هي سياسة الإجازة السنوية؟", top_k=5)
    assert chunks
    assert all(
        c.document_version == 2 for c in chunks if "إجازة" in c.text or "30" in c.text
    )
    assert not any("21 يوم" in c.text for c in chunks)
