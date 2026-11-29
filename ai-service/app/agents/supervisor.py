"""Supervisor agent — coordinates the other agents and owns the plan.

The Supervisor runs first. Its validated output's ``findings`` are
parsed as plan lines (``agent: description``) by
``app/graph/routing.py:plan_from_findings``; the plan is stored on the
state and the router walks it. The Supervisor never does research or
writing itself.
"""

from __future__ import annotations

from app.agents.base import run_agent_node
from app.graph.routing import plan_from_findings
from app.graph.state import GraphState
from app.llm.prompts import (
    SUPERVISOR_PLAN_INSTRUCTION_AR,
    SUPERVISOR_PLAN_INSTRUCTION_EN,
)
from app.llm.provider import LLMProvider
from app.tools.executor import ToolExecutor

AGENT_TYPE = "supervisor"


def make_node(provider: LLMProvider, executor: ToolExecutor):
    """Return the Supervisor node function for the graph."""

    async def supervisor_node(state: GraphState) -> dict:
        extra = (
            SUPERVISOR_PLAN_INSTRUCTION_EN
            if state.language == "en"
            else SUPERVISOR_PLAN_INSTRUCTION_AR
        )
        update = await run_agent_node(
            state, AGENT_TYPE, provider, executor, extra_system=extra
        )
        if update.get("status") == "failed":
            return update
        steps = update.get("steps", [])
        if steps:
            findings = list(steps[0].output.get("findings", []))
            update["plan"] = plan_from_findings(findings)
            update["plan_index"] = 0
        elif update.get("pending_tool_call") is not None:
            # Phase 6 split: the Supervisor's output is parked for the
            # tools node — the plan comes from the parked findings, and
            # the step record (and plan advance) land when the tools
            # node finishes.
            pending = update["pending_tool_call"]
            update["plan"] = plan_from_findings(list(pending.get("findings", [])))
            update["plan_index"] = 0
        return update

    return supervisor_node
