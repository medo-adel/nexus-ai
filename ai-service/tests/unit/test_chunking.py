"""Chunking tests (Phase 5) — Arabic + English, overlap, boundaries."""

import pytest

from app.rag.chunking import chunk_text, detect_language, estimate_tokens


def test_estimate_tokens_scales_with_length():
    assert estimate_tokens("") == 0
    assert estimate_tokens("abcd") == 1
    assert estimate_tokens("a" * 400) == 100


def test_chunking_english_respects_target_and_overlap():
    text = " ".join(f"Sentence number {i} about the policy." for i in range(200))
    chunks = chunk_text(text, chunk_tokens=100, overlap_tokens=20)
    assert len(chunks) > 1
    for chunk in chunks:
        assert chunk.token_count <= 100 or chunk.index == 0  # single unit may fill
        assert chunk.text.strip()
    # Overlap: consecutive chunks share text.
    assert chunks[1].overlap_tokens > 0
    shared = set(chunks[0].text.split()) & set(chunks[1].text.split())
    assert shared


def test_chunking_arabic_document():
    text = (
        "الإجازة السنوية 21 يوم عمل في السنة. "
        "ساعات العمل من 9 صباحًا حتى 5 مساءً. "
        "التأمين الصحي متوفر لجميع الموظفين. "
        "الراتب يُدفع في اليوم الأخير من كل شهر. "
    ) * 30
    chunks = chunk_text(text, chunk_tokens=100, overlap_tokens=20, language="ar")
    assert len(chunks) > 1
    assert all(c.language == "ar" for c in chunks)
    assert all(c.token_count > 0 for c in chunks)
    # Every chunk's text comes from the source (no invented content).
    for chunk in chunks:
        assert chunk.text.strip()[:20] in text


def test_chunking_short_text_is_one_chunk():
    chunks = chunk_text("Short text.", chunk_tokens=1000, overlap_tokens=200)
    assert len(chunks) == 1
    assert chunks[0].index == 0
    assert chunks[0].overlap_tokens == 0


def test_chunking_empty_text_is_no_chunks():
    assert chunk_text("") == []
    assert chunk_text("   \n  ") == []


def test_chunking_invalid_parameters_rejected():
    with pytest.raises(ValueError):
        chunk_text("text", chunk_tokens=0)
    with pytest.raises(ValueError):
        chunk_text("text", chunk_tokens=100, overlap_tokens=100)
    with pytest.raises(ValueError):
        chunk_text("text", chunk_tokens=100, overlap_tokens=150)


def test_chunking_default_parameters_are_1000_200():
    # Seeded sample: long English doc chunked with the locked defaults.
    text = " ".join(f"Policy clause {i} states the rule clearly." for i in range(500))
    chunks = chunk_text(text)
    assert all(c.token_count <= 1000 for c in chunks)
    assert chunks[1].overlap_tokens <= 200


def test_detect_language_arabic_and_english():
    assert detect_language("الإجازة السنوية 21 يوم عمل") == "ar"
    assert detect_language("Annual leave is 21 working days") == "en"
    assert detect_language("") == "ar"
