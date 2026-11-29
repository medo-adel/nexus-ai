"""Reviewer agent — reviews work for quality and policy compliance."""

from __future__ import annotations

from app.agents.base import run_agent_node
from app.graph.state import GraphState
from app.llm.provider import LLMProvider
from app.tools.executor import ToolExecutor

AGENT_TYPE = "reviewer"


def make_node(provider: LLMProvider, executor: ToolExecutor):
    async def reviewer_node(state: GraphState) -> dict:
        return await run_agent_node(state, AGENT_TYPE, provider, executor)

    return reviewer_node
