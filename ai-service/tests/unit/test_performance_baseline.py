"""Performance baselines (Phase 8) — STUBBED measurements only.

Every number printed here is measured against STUBS, never against a
live Ollama model or a live Qdrant:

- chunking: pure Python, no model involved.
- retrieval: keyword embeddings + in-memory fake Qdrant (rag_helpers).
- graph execution: StubLLMProvider returning canned JSON (helpers).

These numbers exist to (a) catch gross regressions in CI, and (b) give
the shape of the measurement procedure. They are NOT Ollama numbers
and must never be quoted as production latency. The real baselines —
Ollama time-to-first-token and tokens/sec for qwen2.5-coder:7b,
embedding throughput for nomic-embed-text:latest, and behaviour under
2-3 concurrent requests — are measured on Mohamed's device with the
procedure in docs/performance/baselines.md.
"""

import asyncio
import time
from pathlib import Path

import pytest
from helpers import StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver
from rag_helpers import make_rag_stack

from app.graph.runner import ExecutionRunner, StartRequest
from app.messaging.publisher import InMemoryEventPublisher
from app.rag.chunking import chunk_text, estimate_tokens

FIXTURES = Path("tests/fixtures/seeded")


def _perf(label: str, value: str) -> None:
    # pytest -s shows these; without -s they are captured but still
    # recorded in the test output on failure.
    print(f"PERF[stubbed] {label}: {value}", flush=True)


def test_chunking_throughput_seeded_documents():
    """Chunk the seeded handbooks (Arabic + English) and time it."""
    for name, language in (("handbook_en.txt", "en"), ("handbook_ar.txt", "ar")):
        text = (FIXTURES / name).read_text(encoding="utf-8")
        started = time.monotonic()
        chunks = chunk_text(text, language=language)
        elapsed_ms = (time.monotonic() - started) * 1000
        chars_per_sec = len(text) / max(elapsed_ms / 1000, 1e-9)
        _perf(
            f"chunking {name}",
            f"{len(text)} chars -> {len(chunks)} chunks in {elapsed_ms:.1f} ms "
            f"({chars_per_sec:,.0f} chars/s)",
        )
        assert chunks, f"expected chunks for {name}"
        # Chunking guarantee: no chunk exceeds the ~1000-token target
        # except for a single unsplittable unit (not present here).
        assert all(estimate_tokens(c.text) <= 1000 for c in chunks)


@pytest.mark.asyncio
async def test_rag_retrieval_latency_stubbed_embeddings():
    """Ingest the seeded handbooks, then time retrieval per query."""
    retriever, pipeline, _, _ = make_rag_stack()
    for name, doc_id in (("handbook_en.txt", "doc-en"), ("handbook_ar.txt", "doc-ar")):
        data = (FIXTURES / name).read_bytes()
        result = await pipeline.ingest(
            organization_id="org-1",
            document_id=doc_id,
            version=1,
            filename=name,
            data=data,
        )
        assert result.chunk_count > 0, name

    for query, expected_doc in (
        ("annual leave", "doc-en"),
        ("الإجازة السنوية", "doc-ar"),
    ):
        started = time.monotonic()
        chunks = await retriever.retrieve("org-1", query, top_k=5)
        elapsed_ms = (time.monotonic() - started) * 1000
        _perf(f"retrieval {query!r}", f"{len(chunks)} chunk(s) in {elapsed_ms:.1f} ms")
        assert chunks, f"expected retrieval results for {query!r}"
        assert chunks[0].document_id == expected_doc


@pytest.mark.asyncio
async def test_graph_execution_wall_time_stub_llm():
    """Full ad-hoc graph run with the stub LLM, timed end to end."""
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(provider, publisher, checkpointer=MemorySaver())
    started = time.monotonic()
    record = await runner.start(
        StartRequest(
            execution_id="exec-perf",
            organization_id="org-1",
            task="Summarise the quarterly report.",
        )
    )
    await asyncio.wait_for(record.task, timeout=60)
    elapsed_s = time.monotonic() - started
    assert record.status == "completed", record.error
    assert record.state is not None
    _perf(
        "graph execution (stub LLM)",
        f"{len(record.state.steps)} steps in {elapsed_s:.2f} s, "
        f"prompt={record.state.token_usage.prompt_tokens} "
        f"completion={record.state.token_usage.completion_tokens}",
    )
