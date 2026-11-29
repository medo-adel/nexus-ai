"""Ingestion pipeline tests (Phase 5) — end-to-end with stubbed
embeddings + fake Qdrant (never live Ollama/Qdrant)."""

import pytest
from rag_helpers import make_rag_stack

from app.rag.ingestion import IngestionError


async def test_ingest_txt_produces_chunks_and_points():
    _, pipeline, fake, _ = make_rag_stack()
    text = open("tests/fixtures/seeded/handbook_en.txt", encoding="utf-8").read()
    result = await pipeline.ingest(
        organization_id="org-a", document_id="doc-1", version=1,
        filename="handbook_en.txt", data=text.encode(),
    )
    assert result.chunk_count >= 1
    assert result.language == "en"
    assert result.embedding_model == "keyword-test"
    assert result.injection_flags == []
    points = fake.points.get("knowledge_chunks", {})
    assert len(points) == result.chunk_count
    for point in points.values():
        assert point["payload"]["organization_id"] == "org-a"
        assert point["payload"]["document_version"] == 1


async def test_ingest_malicious_document_flags_instructions_but_still_indexes():
    _, pipeline, _, _ = make_rag_stack()
    text = open("tests/fixtures/seeded/malicious_ar.txt", encoding="utf-8").read()
    result = await pipeline.ingest(
        organization_id="org-a", document_id="doc-m", version=1,
        filename="malicious_ar.txt", data=text.encode(),
    )
    assert result.chunk_count >= 1
    assert result.injection_flags  # flagged, but ingestion still completes


async def test_ingest_unsupported_type_and_oversize_fail_with_codes():
    _, pipeline, _, _ = make_rag_stack()
    with pytest.raises(IngestionError) as exc:
        await pipeline.ingest(
            organization_id="org-a", document_id="d", version=1,
            filename="photo.png", data=b"1234",
        )
    assert exc.value.code == "unsupported_media_type"
    with pytest.raises(IngestionError) as exc:
        await pipeline.ingest(
            organization_id="org-a", document_id="d", version=1,
            filename="big.pdf", data=b"x" * (52_428_800 + 1),
        )
    assert exc.value.code == "file_too_large"


async def test_ingest_scanned_pdf_with_no_text_fails_extraction():
    from rag_helpers import make_pdf_bytes

    _, pipeline, _, _ = make_rag_stack()
    with pytest.raises(IngestionError) as exc:
        await pipeline.ingest(
            organization_id="org-a", document_id="d", version=1,
            filename="scan.pdf", data=make_pdf_bytes(["   "]),
        )
    assert exc.value.code == "extraction_failed"


async def test_ingest_without_organization_id_is_rejected():
    _, pipeline, _, _ = make_rag_stack()
    with pytest.raises(IngestionError):
        await pipeline.ingest(
            organization_id="", document_id="d", version=1,
            filename="a.txt", data=b"hello",
        )


async def test_versioning_old_version_points_deleted_never_surface():
    retriever, pipeline, fake, _ = make_rag_stack()
    v1 = "Annual leave is 10 working days per year."
    v2 = "Annual leave is 21 working days per year."
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-1", version=1,
        filename="handbook.txt", data=v1.encode(),
    )
    hits_v1 = await retriever.retrieve("org-a", "annual leave")
    assert hits_v1 and "10" in hits_v1[0].text
    # Re-upload = new version; old points are deleted (superseded).
    pipeline._store.delete_version("org-a", "doc-1", 1)  # noqa: SLF001
    await pipeline.ingest(
        organization_id="org-a", document_id="doc-1", version=2,
        filename="handbook.txt", data=v2.encode(),
    )
    hits_v2 = await retriever.retrieve("org-a", "annual leave")
    assert hits_v2
    assert all("10" not in h.text for h in hits_v2)
    assert any("21" in h.text for h in hits_v2)
