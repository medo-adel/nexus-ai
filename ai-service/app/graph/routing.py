"""Conditional routing + delegation logic for the single graph.

Routing is deterministic and testable (pure functions over state):

- Supervisor runs first and produces the plan.
- The router then walks the plan in order (sequential in Phase 4;
  parallel branches arrive with workflow definitions in Phase 6).
- After the last planned step: Reviewer, then Documentation, then END.
- The Analyst runs only when the plan names it.
- Iteration / time limits route to failure, never to an infinite loop.

No routing decision is left to an LLM's free text: the Supervisor's
plan is a validated list of agent names, and this module is the only
place that turns the plan into edges.
"""

from __future__ import annotations

from langgraph.graph import END

from app.graph.state import GraphState, normalize_state

AGENT_NODES = (
    "supervisor",
    "planning",
    "research",
    "developer",
    "database",
    "testing",
    "reviewer",
    "documentation",
    "analyst",
)

# Agents the Supervisor may put in a plan (workers, not the
# coordinator / finisher roles).
PLANNABLE_AGENTS = frozenset(
    {"planning", "research", "developer", "database", "testing", "analyst"}
)

FINISH_SEQUENCE = ("reviewer", "documentation")


def route_after_supervisor(state: GraphState) -> str:
    """After the Supervisor: first planned agent, or reviewer when the
    plan is empty (a trivial task still gets reviewed + documented)."""
    state = normalize_state(state)
    if state.status in ("failed", "cancelled"):
        return END
    if state.plan:
        return state.plan[0].agent_type
    return "reviewer"


def route_after_agent(state: GraphState) -> str:
    """After any worker agent: next planned step, else the finish sequence.

    ``plan_index`` is the NEXT step to run (the node that just ran
    advanced it). The finish sequence is reviewer -> documentation -> END.
    """
    state = normalize_state(state)
    if state.status in ("failed", "cancelled"):
        return "__end__"
    if state.iterations >= state.max_iterations:
        return "__end__"
    if state.plan_index < len(state.plan):
        return state.plan[state.plan_index].agent_type
    # Plan exhausted: reviewer (if not already done) then documentation.
    done_agents = {step.agent_type for step in state.steps}
    if "reviewer" not in done_agents:
        return "reviewer"
    if "documentation" not in done_agents:
        return "documentation"
    return "__end__"


def plan_from_findings(findings: list[str]) -> list[dict]:
    """Parse Supervisor plan lines (``agent: description``) into plan steps.

    Lines naming an unknown agent are dropped (the Supervisor is told
    the allowed list, but the graph never trusts its output blindly).
    An empty/invalid plan yields a minimal default plan.
    """
    plan: list[dict] = []
    for line in findings:
        if ":" not in line:
            continue
        agent, _, description = line.partition(":")
        agent = agent.strip().lower()
        if agent in PLANNABLE_AGENTS:
            plan.append(
                {
                    "agent_type": agent,
                    "description": description.strip(),
                    "requires_approval": False,
                }
            )
    if not plan:
        plan = [
            {
                "agent_type": "research",
                "description": "Research the task.",
                "requires_approval": False,
            },
            {
                "agent_type": "analyst",
                "description": "Analyse the findings.",
                "requires_approval": False,
            },
        ]
    return plan[:5]
