"""Shared RAG test doubles (Phase 5) — keyword embeddings + seeded ingest.

No live Ollama/Qdrant: the keyword embedding maps text to a small
fixed vocabulary (Arabic + English) so retrieval is deterministic and
explainable — a query about leave retrieves the leave chunk, a query
about nothing in the documents retrieves nothing above the threshold.
"""

from __future__ import annotations

import io

from app.llm.provider import EmbeddingResult
from app.rag.embeddings import EmbeddingService
from app.rag.ingestion import IngestionPipeline
from app.rag.retrieval import Retriever
from app.rag.vector_store import FakeQdrantClient, QdrantVectorStore

VOCAB = [
    "leave",
    "إجازة",
    "hours",
    "ساعات",
    "insurance",
    "تأمين",
    "salary",
    "راتب",
    "policy",
    "سياسة",
]
VECTOR_SIZE = len(VOCAB)


class KeywordEmbeddingProvider:
    """Deterministic keyword embeddings (dim = len(VOCAB))."""

    def __init__(self) -> None:
        self.calls: list[list[str]] = []

    @staticmethod
    def vector_for(text: str) -> list[float]:
        lowered = text.lower()
        return [1.0 if word in lowered else 0.0 for word in VOCAB]

    async def generate(  # pragma: no cover
        self, prompt: str, model: str | None = None, **kwargs: object
    ):
        raise NotImplementedError("Keyword provider does not generate.")

    async def embed(self, texts: list[str], model: str | None = None) -> EmbeddingResult:
        self.calls.append(list(texts))
        return EmbeddingResult(
            embeddings=[self.vector_for(t) for t in texts], model=model or "keyword-test"
        )


def make_rag_stack() -> tuple[
    Retriever, IngestionPipeline, FakeQdrantClient, KeywordEmbeddingProvider
]:
    """Build (retriever, pipeline, fake Qdrant, provider) for tests."""
    provider = KeywordEmbeddingProvider()
    embeddings = EmbeddingService(provider, model="keyword-test", vector_size=VECTOR_SIZE)
    fake = FakeQdrantClient()
    store = QdrantVectorStore(client=fake, vector_size=VECTOR_SIZE)
    return Retriever(embeddings, store), IngestionPipeline(embeddings, store), fake, provider


def make_pdf_bytes(lines: list[str]) -> bytes:
    """Minimal valid single-page PDF with the given text lines.

    Built by hand with correct xref offsets so pypdf can extract it.
    ASCII only (tests use English lines for PDF; Arabic is covered by
    TXT/DOCX fixtures).
    """
    content = "\n".join(
        f"BT /F1 12 Tf 72 {720 - i * 20} Td ({_pdf_escape(line)}) Tj ET"
        for i, line in enumerate(lines)
    )
    stream = content.encode("latin-1")
    objects: list[bytes] = [
        b"<< /Type /Catalog /Pages 2 0 R >>",
        b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] "
        b"/Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>",
        b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        b"<< /Length " + str(len(stream)).encode() + b" >>\nstream\n" + stream + b"\nendstream",
    ]
    out = bytearray(b"%PDF-1.4\n")
    offsets = []
    for i, body in enumerate(objects, start=1):
        offsets.append(len(out))
        out += f"{i} 0 obj\n".encode() + body + b"\nendobj\n"
    xref_pos = len(out)
    out += f"xref\n0 {len(objects) + 1}\n".encode()
    out += b"0000000000 65535 f \n"
    for offset in offsets:
        out += f"{offset:010d} 00000 n \n".encode()
    out += (
        f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\n"
        f"startxref\n{xref_pos}\n%%EOF\n"
    ).encode()
    return bytes(out)


def _pdf_escape(text: str) -> str:
    return text.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")


def make_docx_bytes(paragraphs: list[str]) -> bytes:
    """Build a real .docx in memory via python-docx."""
    import docx

    document = docx.Document()
    for paragraph in paragraphs:
        document.add_paragraph(paragraph)
    buffer = io.BytesIO()
    document.save(buffer)
    return buffer.getvalue()
