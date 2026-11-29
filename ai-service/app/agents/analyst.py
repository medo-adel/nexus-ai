"""Analyst agent — analyses data and produces structured findings.

Phase 5: for a knowledge question the analyst adds a structured
summary of the grounded answer (sources used, whether the documents
contained an answer, citation count) to its step output. It never
adds new factual claims: the summary is computed from the research
step's grounded answer, not generated. Other runs are unchanged.
"""

from __future__ import annotations

from app.agents.base import run_agent_node
from app.agents.documentation import grounded_from_steps
from app.graph.state import GraphState
from app.llm.provider import LLMProvider
from app.tools.executor import ToolExecutor

AGENT_TYPE = "analyst"


def make_node(provider: LLMProvider, executor: ToolExecutor):
    async def analyst_node(state: GraphState) -> dict:
        update = await run_agent_node(state, AGENT_TYPE, provider, executor)
        if update.get("status") == "failed":
            return update
        grounded = grounded_from_steps(state)
        if grounded is not None and update.get("steps"):
            step = update["steps"][0]
            step.output["knowledge_summary"] = {
                "found": grounded.found,
                "citation_count": len(grounded.citations),
                "sources_used": grounded.sources_used,
                "language": grounded.language,
            }
        return update

    return analyst_node
