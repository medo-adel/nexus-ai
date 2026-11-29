"""Documentation agent — writes the final report from verified outputs.

Phase 5: when a research step produced a ``grounded_answer`` (knowledge
question), the report is built mechanically from it
(``app/rag/report.py``): question, grounded answer, citations, sources
used. The report never adds claims beyond the grounded answer, and a
not-found answer produces a report that says so. For non-knowledge
runs the previous behaviour is unchanged (report = step summary +
findings).

Its step output becomes the execution's final ``output`` (the report),
so the caller can read the finished result from the execution record.
"""

from __future__ import annotations

from app.agents.base import run_agent_node
from app.graph.state import GraphState, StepRecord
from app.llm.provider import LLMProvider
from app.rag.citations import Citation
from app.rag.grounding import GroundedAnswer
from app.rag.report import build_report
from app.tools.executor import ToolExecutor

AGENT_TYPE = "documentation"


def grounded_from_steps(state: GraphState) -> GroundedAnswer | None:
    """Recover the research step's grounded answer, if any."""
    for step in reversed(state.steps):
        payload = step.output.get("grounded_answer") if isinstance(step.output, dict) else None
        if not payload:
            continue
        citations = [
            Citation(
                document_id=str(c.get("documentId", "")),
                document_name=str(c.get("documentName", "")),
                document_version=int(c.get("documentVersion", 1)),
                chunk_id=str(c.get("chunkId", "")),
                excerpt=str(c.get("excerpt", "")),
                page=c.get("page"),
            )
            for c in payload.get("citations", [])
        ]
        return GroundedAnswer(
            answer=str(payload.get("answer", "")),
            language=str(payload.get("language", state.language)),
            citations=citations,
            found=bool(payload.get("found", False)),
            sources_used=list(payload.get("sources_used", [])),
        )
    return None


def make_node(provider: LLMProvider, executor: ToolExecutor):
    async def documentation_node(state: GraphState) -> dict:
        grounded = grounded_from_steps(state)
        if grounded is not None:
            question = str(state.input.get("question", "") or state.task or "")
            report = build_report(question, grounded, execution_id=state.execution_id)
            record = StepRecord(
                step_id=f"documentation-{state.execution_id[:8]}",
                agent_type=AGENT_TYPE,
                step_type="LlmCall",
                status="completed",
                summary=report.answer,
                output={"report": report.to_dict()},
            )
            return {
                "steps": [record],
                "notes": [report.answer],
                "current_agent": AGENT_TYPE,
                "iterations": 1,
                "output": report.to_dict(),
                "status": "completed",
            }
        update = await run_agent_node(state, AGENT_TYPE, provider, executor)
        if update.get("status") == "failed":
            return update
        steps = update.get("steps", [])
        if steps:
            step = steps[0]
            update["output"] = {
                "report": step.summary,
                "findings": list(step.output.get("findings", [])),
            }
            update["status"] = "completed"
        return update

    return documentation_node
