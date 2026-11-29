"""Research agent — searches the web and the organisation's own data.

Phase 5: when the execution input carries a knowledge question
(``knowledge_question: true``, set by the .NET ``POST .../knowledge/ask``
flow), this node answers ONLY from retrieved chunks:

1. Retrieve per-org filtered chunks (mandatory ``organization_id``).
2. Compose a GROUNDED answer extractively from the chunk text
   (``app/rag/grounding.py``). The answer text is extractive by design
   in v1: an LLM rephrase could introduce claims with no citation, and
   citation validity must be mechanical, not judged by inspection.
   The LLM is still the agent for non-knowledge research (web search).
3. No chunks → an honest "not in the documents" answer in the
   question's language (a completed step, never a failure, never an
   invented answer).
4. Ingested text is untrusted data: chunks are sanitised (delimited +
   instruction-scanned) before use; a flagged chunk is still usable as
   evidence — the instruction inside it is never obeyed, and the flag
   is recorded on the step.

The step output carries ``grounded_answer`` (answer + citations +
``found``), which the Documentation agent turns into the report.
"""

from __future__ import annotations

import time
import uuid

from app.agents.base import _failed_step, run_agent_node
from app.graph.state import GraphState, StepRecord, TokenUsage, normalize_state
from app.llm.provider import LLMProvider
from app.rag.grounding import answer_from_chunks
from app.rag.retrieval import Retriever
from app.tools.executor import ToolExecutor

AGENT_TYPE = "research"


def make_node(provider: LLMProvider, executor: ToolExecutor, retriever: Retriever | None = None):
    async def research_node(state: GraphState) -> dict:
        state = normalize_state(state)
        if state.input.get("knowledge_question"):
            return await _grounded_research(state, retriever)
        return await run_agent_node(state, AGENT_TYPE, provider, executor)

    return research_node


async def _grounded_research(state: GraphState, retriever: Retriever | None) -> dict:
    started = time.monotonic()
    step_id = f"research-{uuid.uuid4().hex[:8]}"
    question = str(state.input.get("question", "") or state.task or "")
    language = str(state.input.get("language", state.language or "ar"))
    top_k = int(state.input.get("topK", 5) or 5)
    document_ids = state.input.get("documentIds") or None
    if retriever is None:
        return _failed_step(
            state, step_id, AGENT_TYPE, started, "retrieval_unavailable",
            "Knowledge retrieval is unavailable: no retriever is configured "
            "in the AI service (Qdrant/Ollama not reachable at startup).",
        )
    if not question.strip():
        return _failed_step(
            state, step_id, AGENT_TYPE, started, "invalid_request",
            "A knowledge question is required.",
        )
    try:
        chunks = await retriever.retrieve(
            organization_id=state.organization_id,
            query=question,
            top_k=top_k,
            document_ids=document_ids,
        )
    except Exception as exc:  # noqa: BLE001 — retrieval failure is a step failure.
        return _failed_step(
            state, step_id, AGENT_TYPE, started, "retrieval_failed",
            f"Knowledge retrieval failed: {exc}",
        )
    grounded = answer_from_chunks(question, chunks, language)
    record = StepRecord(
        step_id=step_id,
        agent_type=AGENT_TYPE,
        step_type="LlmCall",
        status="completed",
        summary=grounded.answer,
        output={
            "findings": [c.excerpt for c in grounded.citations],
            "grounded_answer": {
                "question": question,
                "answer": grounded.answer,
                "language": grounded.language,
                "citations": [c.to_dict() for c in grounded.citations],
                "found": grounded.found,
                "sources_used": grounded.sources_used,
            },
            "next_action": "reviewer",
            "done": False,
        },
        injection_flags=grounded.injection_flags,
    )
    update: dict = {
        "steps": [record],
        "notes": [grounded.answer] + [c.excerpt for c in grounded.citations],
        "current_agent": AGENT_TYPE,
        "iterations": 1,
        "token_usage": TokenUsage(),
    }
    current_step = (
        state.plan[state.plan_index] if 0 <= state.plan_index < len(state.plan) else None
    )
    if current_step is not None and current_step.agent_type == AGENT_TYPE:
        update["plan_index"] = state.plan_index + 1
    return update
