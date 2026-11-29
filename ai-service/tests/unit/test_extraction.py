"""Extraction tests (Phase 5) — PDF/DOCX/TXT/MD/CSV from generated fixtures."""

import pytest
from rag_helpers import make_docx_bytes, make_pdf_bytes

from app.rag.extraction import (
    MAX_FILE_SIZE_BYTES,
    ExtractionError,
    extract_text,
    file_type_for_extension,
    validate_upload,
)


def test_validate_upload_accepts_allowed_types_and_50mb():
    assert validate_upload("handbook.pdf", 1024) == "PDF"
    assert validate_upload("notes.MD", 1024) == "MD"
    assert validate_upload("data.csv", MAX_FILE_SIZE_BYTES) == "CSV"


def test_validate_upload_rejects_oversize_and_unknown_type():
    with pytest.raises(ExtractionError) as exc:
        validate_upload("big.pdf", MAX_FILE_SIZE_BYTES + 1)
    assert exc.value.code == "file_too_large"
    with pytest.raises(ExtractionError) as exc:
        validate_upload("photo.png", 1024)
    assert exc.value.code == "unsupported_media_type"
    with pytest.raises(ExtractionError):
        validate_upload("empty.txt", 0)


def test_file_type_for_extension():
    assert file_type_for_extension("a.docx") == "DOCX"
    assert file_type_for_extension("a.markdown") == "MD"
    assert file_type_for_extension("a.exe") is None


def test_extract_txt_and_markdown_arabic():
    text = "الإجازة السنوية 21 يوم عمل في السنة."
    extracted = extract_text(text.encode("utf-8"), "TXT")
    assert text in extracted.text
    assert extracted.has_text
    md = extract_text("# Title\n\nSome text.".encode(), "MD")
    assert "Some text." in md.text


def test_extract_csv_renders_rows_as_text():
    csv_bytes = "name,leave_days\nAhmed,21\nMona,21\n".encode()
    extracted = extract_text(csv_bytes, "CSV")
    assert "name: Ahmed" in extracted.text
    assert "leave_days: 21" in extracted.text


def test_extract_docx_real_fixture():
    data = make_docx_bytes(["Annual leave is 21 working days.", "Working hours are 9am to 5pm."])
    extracted = extract_text(data, "DOCX")
    assert "Annual leave is 21 working days." in extracted.text
    assert "Working hours are 9am to 5pm." in extracted.text


def test_extract_pdf_real_fixture():
    data = make_pdf_bytes(["Annual leave is 21 working days.", "Working hours are 9am to 5pm."])
    extracted = extract_text(data, "PDF")
    assert "Annual leave is 21 working days." in extracted.text
    assert "Working hours are 9am to 5pm." in extracted.text
    assert len(extracted.pages) == 1


def test_extract_pdf_with_no_text_fails_honestly():
    # A PDF with no text (scanned image equivalent): no OCR in Phase 5.
    data = make_pdf_bytes(["   "])
    with pytest.raises(ExtractionError) as exc:
        extract_text(data, "PDF")
    assert exc.value.code == "extraction_failed"


def test_extract_empty_txt_fails():
    with pytest.raises(ExtractionError) as exc:
        extract_text(b"   ", "TXT")
    assert exc.value.code == "extraction_failed"


def test_extract_unknown_type_rejected():
    with pytest.raises(ExtractionError) as exc:
        extract_text(b"data", "EXE")
    assert exc.value.code == "unsupported_media_type"
