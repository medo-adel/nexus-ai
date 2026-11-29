"""Ollama LLM provider — the only LLM backend in Phase 2 (local Ollama).

Calls the real Ollama HTTP API with httpx:

- generation: ``POST {ollama_url}/api/generate`` (``stream: false``)
- embeddings: ``POST {ollama_url}/api/embed`` (``input``: list of texts)

Model names come from the call argument, falling back to the configured
default — never hardcoded here. Timeouts come from config. Any transport
failure or non-2xx response raises :class:`LLMUnavailableError`; failures
are never swallowed into a fake success.
"""

from __future__ import annotations

import time

import httpx

from app.config import Settings, get_settings
from app.llm.provider import (
    EmbeddingResult,
    LLMGenerateResult,
    LLMUnavailableError,
)


class OllamaProvider:
    """LLM provider backed by a local Ollama server."""

    def __init__(self, settings: Settings | None = None) -> None:
        self._settings = settings or get_settings()

    @property
    def generation_model(self) -> str:
        return self._settings.ollama_generation_model

    @property
    def embedding_model(self) -> str:
        return self._settings.ollama_embedding_model

    async def generate(
        self, prompt: str, model: str | None = None, **kwargs: object
    ) -> LLMGenerateResult:
        """Generate text via Ollama ``/api/generate`` (non-streaming)."""
        chosen_model = model or self._settings.ollama_generation_model
        payload: dict[str, object] = {
            "model": chosen_model,
            "prompt": prompt,
            "stream": False,
        }
        if kwargs:
            payload["options"] = dict(kwargs)
        started = time.monotonic()
        try:
            async with httpx.AsyncClient(
                base_url=self._settings.ollama_url,
                timeout=self._settings.ollama_timeout_seconds,
                # Internal-only service: never route local Ollama calls
                # through proxy env vars (and never let a malformed proxy
                # entry break client construction).
                trust_env=False,
            ) as client:
                response = await client.post("/api/generate", json=payload)
        except httpx.HTTPError as exc:
            raise LLMUnavailableError(
                f"Ollama unreachable at {self._settings.ollama_url}: {exc}"
            ) from exc
        latency_ms = int((time.monotonic() - started) * 1000)
        if not 200 <= response.status_code < 300:
            raise LLMUnavailableError(
                f"Ollama /api/generate returned HTTP {response.status_code}: "
                f"{response.text[:500]}"
            )
        data = response.json()
        # Ollama reports prompt_eval_count / eval_count when available;
        # when absent the counts stay None — they are never invented.
        prompt_tokens = data.get("prompt_eval_count")
        completion_tokens = data.get("eval_count")
        total_tokens = (
            (prompt_tokens + completion_tokens)
            if isinstance(prompt_tokens, int)
            and isinstance(completion_tokens, int)
            else None
        )
        return LLMGenerateResult(
            text=data.get("response", ""),
            model=data.get("model", chosen_model),
            prompt_tokens=prompt_tokens if isinstance(prompt_tokens, int) else None,
            completion_tokens=(
                completion_tokens if isinstance(completion_tokens, int) else None
            ),
            total_tokens=total_tokens,
            latency_ms=latency_ms,
        )

    async def embed(
        self, texts: list[str], model: str | None = None
    ) -> EmbeddingResult:
        """Embed texts via Ollama ``/api/embed`` (one vector per text)."""
        chosen_model = model or self._settings.ollama_embedding_model
        started = time.monotonic()
        try:
            async with httpx.AsyncClient(
                base_url=self._settings.ollama_url,
                timeout=self._settings.ollama_timeout_seconds,
                # Internal-only service: never route local Ollama calls
                # through proxy env vars (see generate()).
                trust_env=False,
            ) as client:
                response = await client.post(
                    "/api/embed",
                    json={"model": chosen_model, "input": list(texts)},
                )
        except httpx.HTTPError as exc:
            raise LLMUnavailableError(
                f"Ollama unreachable at {self._settings.ollama_url}: {exc}"
            ) from exc
        latency_ms = int((time.monotonic() - started) * 1000)
        if not 200 <= response.status_code < 300:
            raise LLMUnavailableError(
                f"Ollama /api/embed returned HTTP {response.status_code}: "
                f"{response.text[:500]}"
            )
        data = response.json()
        embeddings = data.get("embeddings", [])
        if len(embeddings) != len(texts):
            raise LLMUnavailableError(
                f"Ollama returned {len(embeddings)} embeddings for "
                f"{len(texts)} input texts"
            )
        return EmbeddingResult(
            embeddings=[list(map(float, vec)) for vec in embeddings],
            model=data.get("model", chosen_model),
            latency_ms=latency_ms,
        )
