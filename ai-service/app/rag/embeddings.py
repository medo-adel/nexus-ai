"""Embeddings (Phase 5) — nomic-embed-text:latest via the Ollama provider.

Thin wrapper over :class:`app.llm.provider.LLMProvider` (``embed``):
batches texts, checks that every returned vector has the configured
dimension, and raises honest errors (never a fake/zero vector).

Vector dimension: ``nomic-embed-text`` is EXPECTED to be 768, but that
was flagged open in Phase 1 — the size is CONFIGURABLE
(``NEXUS_QDRANT_VECTOR_SIZE``, default 768) and must be verified
against the running model on Mohamed's device (see ADR-011). The
first embedding call validates the real dimension against the
configured one and raises :class:`EmbeddingDimensionError` on a
mismatch instead of silently storing wrong-sized vectors.
"""

from __future__ import annotations

from app.llm.provider import LLMProvider, LLMUnavailableError

DEFAULT_VECTOR_SIZE = 768
DEFAULT_EMBEDDING_MODEL = "nomic-embed-text:latest"
EMBED_BATCH_SIZE = 32


class EmbeddingError(Exception):
    """Embedding failed; ``code`` is a contract §10.1 error code."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


class EmbeddingDimensionError(EmbeddingError):
    """The model returned a vector size different from the configured one."""

    def __init__(self, expected: int, actual: int, model: str) -> None:
        super().__init__(
            "embedding_failed",
            f"Embedding model {model} returned vectors of dimension {actual}, "
            f"but NEXUS_QDRANT_VECTOR_SIZE is {expected}. Fix the configured "
            "vector size (see ADR-011) and recreate the Qdrant collection.",
        )
        self.expected = expected
        self.actual = actual


class EmbeddingService:
    """Embeds texts with the configured embedding model via a provider."""

    def __init__(
        self,
        provider: LLMProvider,
        model: str = DEFAULT_EMBEDDING_MODEL,
        vector_size: int = DEFAULT_VECTOR_SIZE,
        batch_size: int = EMBED_BATCH_SIZE,
    ) -> None:
        self._provider = provider
        self.model = model
        self.vector_size = vector_size
        self.batch_size = max(1, batch_size)
        self._dimension_verified = False

    async def embed_texts(self, texts: list[str]) -> list[list[float]]:
        """Embed ``texts`` in order; one vector per text. Raises EmbeddingError."""
        if not texts:
            return []
        vectors: list[list[float]] = []
        for start in range(0, len(texts), self.batch_size):
            batch = texts[start : start + self.batch_size]
            try:
                result = await self._provider.embed(batch, model=self.model)
            except LLMUnavailableError as exc:
                raise EmbeddingError(
                    "embedding_failed", f"Embedding backend unavailable: {exc}"
                ) from exc
            if len(result.embeddings) != len(batch):
                raise EmbeddingError(
                    "embedding_failed",
                    "Embedding backend returned "
                    f"{len(result.embeddings)} vectors for {len(batch)} texts.",
                )
            for vector in result.embeddings:
                if len(vector) != self.vector_size:
                    raise EmbeddingDimensionError(self.vector_size, len(vector), self.model)
                vectors.append([float(v) for v in vector])
        self._dimension_verified = True
        return vectors

    async def embed_query(self, query: str) -> list[float]:
        """Embed a single query string."""
        vectors = await self.embed_texts([query])
        return vectors[0]

    @property
    def dimension_verified(self) -> bool:
        return self._dimension_verified
