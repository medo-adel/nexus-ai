"""Graph construction — the single 9-agent LangGraph.

Nodes: the 9 agents (``app/agents/``). Each agent is TWO nodes
(Phase 6 split, see ``app/agents/base.py``): ``<agent>`` (generate:
LLM call + validation) and ``<agent>_tools`` (tool execution, where
the tool-approval interrupt lives). Splitting the interrupt out of
the LLM node is what stops the interrupted agent's LLM call running
twice on resume.

Edges: START → supervisor → router (plan order) → … → reviewer →
documentation → END. Routing is the deterministic logic in
``app/graph/routing.py``; the graph never lets an LLM's free text
choose the next node.

The compiled graph needs a checkpointer (see ``checkpoints.py``) for
pause / resume / resume-after-restart and for approval interrupts.
"""

from __future__ import annotations

from langgraph.graph import END, START, StateGraph

from app.agents import (
    analyst,
    database,
    developer,
    documentation,
    planning,
    research,
    reviewer,
    supervisor,
    testing,
)
from app.agents.base import run_agent_tools
from app.graph.routing import route_after_agent, route_after_supervisor
from app.graph.state import GraphState, normalize_state
from app.llm.provider import LLMProvider
from app.tools.executor import ToolExecutor

_WORKER_NODES = (
    "planning",
    "research",
    "developer",
    "database",
    "testing",
    "analyst",
)

_NODE_MODULES = {
    "supervisor": supervisor,
    "planning": planning,
    "research": research,
    "developer": developer,
    "database": database,
    "testing": testing,
    "reviewer": reviewer,
    "documentation": documentation,
    "analyst": analyst,
}


def _route_after_reviewer(state: GraphState) -> str:
    state = normalize_state(state)
    if state.status in ("failed", "cancelled"):
        return END
    return "documentation"


def _route_after_documentation(state: GraphState) -> str:
    state = normalize_state(state)
    return END


def _next_after_agent(agent: str, state: GraphState) -> str:
    """Where the run goes after ``agent`` finishes a step (no tools pending)."""
    if agent == "supervisor":
        return route_after_supervisor(state)
    if agent == "reviewer":
        return _route_after_reviewer(state)
    if agent == "documentation":
        return _route_after_documentation(state)
    return route_after_agent(state)


def _route_after_generate(agent: str):
    """After the generate node: tools node when calls are parked, else the normal next step."""

    def route(state: GraphState) -> str:
        state = normalize_state(state)
        if state.status in ("failed", "cancelled"):
            return END
        if state.pending_tool_call is not None:
            return f"{agent}_tools"
        return _next_after_agent(agent, state)

    return route


def _route_after_tools(agent: str):
    """After the tools node: back to generate on modification, else the normal next step."""

    def route(state: GraphState) -> str:
        state = normalize_state(state)
        if state.status in ("failed", "cancelled"):
            return END
        if state.regenerate_note is not None:
            return agent
        return _next_after_agent(agent, state)

    return route


def build_graph(
    provider: LLMProvider,
    executor: ToolExecutor,
    checkpointer: object | None = None,
    retriever: object | None = None,
):
    """Build + compile the single 9-agent graph.

    ``checkpointer`` is a LangGraph checkpointer (SQLite in production,
    memory in tests). Without one, pause/resume and interrupts do not
    persist — the runner always passes one. ``retriever`` (Phase 5) is
    passed to the Research node only; when None, knowledge questions
    fail honestly with ``retrieval_unavailable`` instead of answering
    without sources.
    """
    graph = StateGraph(GraphState)
    for name, module in _NODE_MODULES.items():
        if name == "research":
            graph.add_node(name, module.make_node(provider, executor, retriever))
        else:
            graph.add_node(name, module.make_node(provider, executor))
        graph.add_node(
            f"{name}_tools",
            _make_tools_node(name, provider, executor),
        )

    graph.add_edge(START, "supervisor")
    for name in _NODE_MODULES:
        graph.add_conditional_edges(
            name,
            _route_after_generate(name),
            _generate_destinations(name),
        )
        graph.add_conditional_edges(
            f"{name}_tools",
            _route_after_tools(name),
            _tools_destinations(name),
        )
    return graph.compile(checkpointer=checkpointer)


def _make_tools_node(agent: str, provider: LLMProvider, executor: ToolExecutor):
    """Tools node for ``agent`` (see app/agents/base.py: run_agent_tools)."""

    async def tools_node(state: GraphState) -> dict:
        return await run_agent_tools(state, agent, provider, executor)

    return tools_node


def _generate_destinations(agent: str) -> dict:
    """Conditional-edge destinations from ``agent``'s generate node."""
    destinations: dict[str, str] = {
        f"{agent}_tools": f"{agent}_tools",
        END: END,
    }
    for target in _next_targets(agent):
        destinations[target] = target
    return destinations


def _tools_destinations(agent: str) -> dict:
    """Conditional-edge destinations from ``agent``'s tools node."""
    destinations: dict[str, str] = {
        agent: agent,
        END: END,
    }
    for target in _next_targets(agent):
        destinations[target] = target
    return destinations


def _next_targets(agent: str) -> set[str]:
    """Agent node names a run can go to after ``agent`` finishes."""
    if agent == "supervisor":
        return {"reviewer", *_WORKER_NODES}
    if agent == "reviewer":
        return {"documentation"}
    if agent == "documentation":
        return set()
    return {"reviewer", "documentation", *_WORKER_NODES}
