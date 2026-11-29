"""LLM provider abstraction (Phase 2).

A small Protocol/ABC so the rest of the service depends on the interface,
not on Ollama. No implementation here pretends to call a model: the real
call lives in :mod:`app.llm.ollama`.
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import Protocol, runtime_checkable


class LLMUnavailableError(Exception):
    """Raised when the LLM backend cannot be reached or returns an error.

    Callers must surface this as a 503-style failure, never swallow it
    into a fake success response.
    """


@dataclass
class LLMGenerateResult:
    """Result of a text-generation call."""

    text: str
    model: str
    # Token counts are reported ONLY when the provider returns them.
    # They are None (not invented) when the provider does not report them.
    prompt_tokens: int | None = None
    completion_tokens: int | None = None
    total_tokens: int | None = None
    latency_ms: int = 0


@dataclass
class EmbeddingResult:
    """Result of an embedding call (one vector per input text, in order)."""

    embeddings: list[list[float]] = field(default_factory=list)
    model: str = ""
    latency_ms: int = 0


@runtime_checkable
class LLMProvider(Protocol):
    """Interface every LLM backend must implement."""

    async def generate(
        self, prompt: str, model: str | None = None, **kwargs: object
    ) -> LLMGenerateResult:
        """Generate text for ``prompt``.

        ``model`` overrides the configured default for this one call;
        when ``None`` the provider uses its configured generation model.
        """
        ...

    async def embed(
        self, texts: list[str], model: str | None = None
    ) -> EmbeddingResult:
        """Embed ``texts`` (one vector per text, in input order).

        ``model`` overrides the configured default for this one call;
        when ``None`` the provider uses its configured embedding model.
        """
        ...
