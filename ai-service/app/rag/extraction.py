"""Text extraction (Phase 5) — PDF / DOCX / TXT / Markdown / CSV.

Real extraction via ``pypdf`` and ``python-docx`` (both verified
installable from PyPI in this VM, 2026-11-29). No OCR: a scanned
document with no extractable text yields empty text and the ingestion
pipeline reports ``extraction_failed`` — it is never silently treated
as an empty-but-successful document. CSV rows are rendered as
``header: value`` lines so they chunk and retrieve like prose.

Nothing here executes file content: extracted text is DATA (see
``app/security/injection.py`` — ingestion scans it for instruction-like
content and flags it; flagged text is still stored as data, never obeyed).
"""

from __future__ import annotations

import csv
import io
from dataclasses import dataclass, field

ALLOWED_FILE_TYPES = ("PDF", "DOCX", "TXT", "MD", "CSV")
EXTENSION_TO_TYPE = {
    ".pdf": "PDF",
    ".docx": "DOCX",
    ".txt": "TXT",
    ".md": "MD",
    ".markdown": "MD",
    ".csv": "CSV",
}

MAX_FILE_SIZE_BYTES = 52_428_800  # 50 MB (contract §10)


class ExtractionError(Exception):
    """Extraction failed; ``code`` is a contract §10.1 error code."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


@dataclass
class ExtractedText:
    """Extracted document text, with per-page text when the format has pages."""

    text: str
    pages: list[str] = field(default_factory=list)

    @property
    def has_text(self) -> bool:
        return bool(self.text.strip())


def file_type_for_extension(filename: str) -> str | None:
    """Map a file name to its contract file type, or None if unsupported."""
    lower = filename.lower()
    for ext, file_type in EXTENSION_TO_TYPE.items():
        if lower.endswith(ext):
            return file_type
    return None


def validate_upload(filename: str, size_bytes: int) -> str:
    """Validate an upload (type allow-list + 50 MB). Returns the file type.

    Raises :class:`ExtractionError` with ``file_too_large`` /
    ``unsupported_media_type`` — the same codes the .NET API returns
    (contract §3.6).
    """
    file_type = file_type_for_extension(filename)
    if file_type is None:
        raise ExtractionError(
            "unsupported_media_type",
            f"File type not supported: {filename!r}. "
            "Allowed: PDF, DOCX, TXT, Markdown, CSV.",
        )
    if size_bytes > MAX_FILE_SIZE_BYTES:
        raise ExtractionError(
            "file_too_large",
            f"File is {size_bytes} bytes; the maximum is {MAX_FILE_SIZE_BYTES} bytes (50 MB).",
        )
    if size_bytes <= 0:
        raise ExtractionError("extraction_failed", "File is empty.")
    return file_type


def extract_text(data: bytes, file_type: str) -> ExtractedText:
    """Extract text from raw file bytes. Raises ExtractionError on failure."""
    if file_type == "PDF":
        return _extract_pdf(data)
    if file_type == "DOCX":
        return _extract_docx(data)
    if file_type in ("TXT", "MD"):
        return _extract_plain(data)
    if file_type == "CSV":
        return _extract_csv(data)
    raise ExtractionError("unsupported_media_type", f"Unsupported file type: {file_type}")


def _extract_pdf(data: bytes) -> ExtractedText:
    try:
        from pypdf import PdfReader
    except ImportError as exc:  # pragma: no cover — deps are installed
        raise ExtractionError(
            "extraction_failed", "PDF extraction library is not installed."
        ) from exc
    try:
        reader = PdfReader(io.BytesIO(data))
        pages: list[str] = []
        for page in reader.pages:
            pages.append((page.extract_text() or "").strip())
    except Exception as exc:
        raise ExtractionError("extraction_failed", f"Could not read PDF: {exc}") from exc
    text = "\n\n".join(p for p in pages if p)
    if not text.strip():
        raise ExtractionError(
            "extraction_failed",
            "No extractable text in this PDF (it may be a scanned image — "
            "OCR is not supported in Phase 5).",
        )
    return ExtractedText(text=text, pages=pages)


def _extract_docx(data: bytes) -> ExtractedText:
    try:
        import docx
    except ImportError as exc:  # pragma: no cover — deps are installed
        raise ExtractionError(
            "extraction_failed", "DOCX extraction library is not installed."
        ) from exc
    try:
        document = docx.Document(io.BytesIO(data))
        paragraphs = [p.text for p in document.paragraphs if p.text.strip()]
        for table in document.tables:
            for row in table.rows:
                cells = [c.text.strip() for c in row.cells if c.text.strip()]
                if cells:
                    paragraphs.append(" | ".join(cells))
    except Exception as exc:
        raise ExtractionError("extraction_failed", f"Could not read DOCX: {exc}") from exc
    text = "\n".join(paragraphs)
    if not text.strip():
        raise ExtractionError("extraction_failed", "No extractable text in this DOCX file.")
    return ExtractedText(text=text)


def _extract_plain(data: bytes) -> ExtractedText:
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError:
        try:
            text = data.decode("utf-8", errors="strict")
        except UnicodeDecodeError as exc:
            raise ExtractionError("extraction_failed", "File is not valid UTF-8 text.") from exc
    if not text.strip():
        raise ExtractionError("extraction_failed", "File contains no text.")
    return ExtractedText(text=text)


def _extract_csv(data: bytes) -> ExtractedText:
    try:
        text = data.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise ExtractionError("extraction_failed", "CSV file is not valid UTF-8 text.") from exc
    try:
        rows = list(csv.reader(io.StringIO(text)))
    except csv.Error as exc:
        raise ExtractionError("extraction_failed", f"Could not parse CSV: {exc}") from exc
    rows = [r for r in rows if any(c.strip() for c in r)]
    if not rows:
        raise ExtractionError("extraction_failed", "CSV file contains no rows.")
    header = rows[0]
    lines: list[str] = []
    if len(rows) == 1:
        lines = [", ".join(h.strip() for h in header if h.strip())]
    for row in rows[1:]:
        pairs = [f"{h.strip()}: {c.strip()}" for h, c in zip(header, row) if c.strip()]
        if pairs:
            lines.append(", ".join(pairs))
    if not lines:
        lines = [", ".join(header)]
    return ExtractedText(text="\n".join(lines))
