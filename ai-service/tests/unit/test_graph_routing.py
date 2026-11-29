"""Graph routing + end-to-end graph runs (mock LLM, MemorySaver)."""

import asyncio

import pytest
from helpers import StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver

from app.graph import routing
from app.graph.runner import ExecutionRunner, StartRequest
from app.graph.state import GraphState
from app.messaging.publisher import InMemoryEventPublisher


def test_route_after_agent_walks_plan_in_order():
    state = GraphState(
        execution_id="e1",
        organization_id="o1",
        plan=[
            {"agent_type": "planning", "description": "p"},
            {"agent_type": "research", "description": "r"},
        ],
        plan_index=1,
        steps=[],
    )
    assert routing.route_after_agent(state) == "research"


def test_route_after_agent_finishes_with_reviewer_then_documentation():
    state = GraphState(
        execution_id="e1",
        organization_id="o1",
        plan=[{"agent_type": "research", "description": "r"}],
        plan_index=1,
        steps=[],
    )
    assert routing.route_after_agent(state) == "reviewer"


def test_plan_from_findings_drops_unknown_agents_and_defaults_when_empty():
    plan = routing.plan_from_findings(
        ["research: look things up.", "wizard: cast a spell.", "no colon here"]
    )
    assert [step["agent_type"] for step in plan] == ["research"]
    assert [step["agent_type"] for step in routing.plan_from_findings([])] == [
        "research",
        "analyst",
    ]


async def _run_task(task: str, language: str = "en") -> tuple[ExecutionRunner, object]:
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(provider, publisher, checkpointer=MemorySaver())
    request = StartRequest(
        execution_id="exec-1",
        organization_id="org-1",
        user_id="user-1",
        task=task,
        language=language,
    )
    record = await runner.start(request)
    assert record.task is not None
    await asyncio.wait_for(record.task, timeout=30)
    return runner, publisher


@pytest.mark.asyncio
async def test_full_graph_runs_end_to_end_with_expected_sequence():
    runner, publisher = await _run_task("Summarise Q4 sales.")
    record = runner.get("exec-1")
    assert record is not None
    assert record.status == "completed", record.error
    assert record.state is not None
    sequence = [step.agent_type for step in record.state.steps]
    assert sequence == [
        "supervisor",
        "planning",
        "research",
        "analyst",
        "reviewer",
        "documentation",
    ]
    assert record.state.output.get("report") == "Report written."
    assert record.state.token_usage.total_tokens == 6 * 30
    assert publisher.events_of_type("execution.completed"), "no completed event"
    step_events = publisher.events_of_type("execution.step.completed")
    assert [e["data"]["agentType"] for e in step_events] == sequence


@pytest.mark.asyncio
async def test_full_graph_runs_arabic_task():
    runner, _ = await _run_task("لخّص مبيعات الربع الرابع.", language="ar")
    record = runner.get("exec-1")
    assert record is not None
    assert record.status == "completed", record.error
    assert record.state is not None
    assert record.state.output.get("report") == "Report written."


@pytest.mark.asyncio
async def test_invalid_agent_output_fails_cleanly():
    provider = StubLLMProvider({"research": "this is not json at all {{{"})
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(provider, publisher, checkpointer=MemorySaver())
    record = await runner.start(
        StartRequest(
            execution_id="exec-bad",
            organization_id="org-1",
            task="Do research.",
        )
    )
    assert record.task is not None
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "failed"
    assert record.state is not None
    assert record.state.error_code == "output_validation_failed"
    failed_events = publisher.events_of_type("execution.failed")
    assert failed_events
    assert failed_events[0]["data"]["error"]["code"] == "output_validation_failed"
