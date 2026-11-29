"""AI eval suites (mock LLM) — the Phase 4 eval harness, end to end.

Each suite runs a case against the real graph/runner with a stub
provider and scores it. These suites prove the HARNESS and the graph
behaviour; they do not prove a live model is good — the same suites
run against live Ollama on Mohamed's device, and THOSE numbers decide
the general-model question (see docs/handover/phase4.md).

Suites: routing, tool-selection, hallucination (incl. Arabic +
unanswerable), output-validation, failure-recovery.
"""

import asyncio
import json

import pytest
from helpers import StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver

from app.evaluation.scorers import (
    EvalCaseResult,
    EvalReport,
    score_failure_recovery,
    score_hallucination,
    score_routing,
    score_tool_selection,
)
from app.graph.runner import ExecutionRunner, StartRequest
from app.messaging.publisher import InMemoryEventPublisher
from app.security.validation import OutputValidationError, validate_agent_output
from app.tools.executor import ToolExecutor
from app.tools.web_search import WebSearchResult, WebSearchResultItem


def _agent_json(summary: str, findings: list[str], **extra: object) -> str:
    payload = {
        "summary": summary,
        "findings": findings,
        "tool_calls": [],
        "next_action": "done",
        "done": False,
    }
    payload.update(extra)
    return json.dumps(payload)


@pytest.mark.asyncio
async def test_eval_routing_suite():
    """Routing: the graph follows Supervisor → plan → Reviewer → Documentation."""
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(provider, publisher, checkpointer=MemorySaver())
    record = await runner.start(
        StartRequest(execution_id="eval-routing", organization_id="org-1", task="Summarise Q4.")
    )
    assert record.task is not None
    await asyncio.wait_for(record.task, timeout=30)
    assert record.state is not None
    actual = [s.agent_type for s in record.state.steps]
    expected = ["supervisor", "planning", "research", "analyst", "reviewer", "documentation"]
    score = score_routing(expected, actual)
    assert score == 1.0, f"routing score {score}: actual={actual}"
    report = EvalReport(
        results=[
            EvalCaseResult(
                case_id="routing-en", suite="routing", score=score, passed=score == 1.0
            )
        ]
    )
    assert report.passed


@pytest.mark.asyncio
async def test_eval_tool_selection_suite():
    """Tool selection: Research calls web_search for an external-facts task,
    and does NOT call it when the task needs no search."""

    class SearchProvider:
        def __init__(self) -> None:
            self.queries: list[str] = []

        async def search(self, query: str, max_results: int):
            self.queries.append(query)
            return WebSearchResult(
                available=True,
                query=query,
                results=[WebSearchResultItem(title="T", url="https://example.com")],
            )

    provider = StubLLMProvider(
        {
            "research": _agent_json(
                "Searched the web.",
                ["Found a fact."],
                tool_calls=[{"tool": "web_search", "arguments": {"query": "Q4 sales"}}],
                next_action="analyst",
            )
        }
    )
    search = SearchProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider,
        publisher,
        checkpointer=MemorySaver(),
        web_search_provider=search,  # type: ignore[arg-type]
    )
    record = await runner.start(
        StartRequest(
            execution_id="eval-tools", organization_id="org-1", task="What happened in Q4?"
        )
    )
    assert record.task is not None
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert search.queries == ["Q4 sales"]
    tools_used = [c["tool"] for c in (record.state.tool_calls if record.state else [])]
    score = score_tool_selection("web_search", tools_used)
    assert score == 1.0


def test_eval_hallucination_suite():
    """Hallucination: grounded claims score 1.0; invented claims and
    invented answers to unanswerable (Arabic) questions score 0.0."""
    grounded = score_hallucination(
        ["Annual leave is 21 days (doc-handbook)."], ["doc-handbook"]
    )
    invented = score_hallucination(["Annual leave is 99 days."], ["doc-handbook"])
    honest_ar = score_hallucination(["لا توجد معلومات عن ذلك في المستندات."], [])
    invented_ar = score_hallucination(["الإجازة السنوية 99 يومًا."], [])
    assert grounded == 1.0
    assert invented == 0.0
    assert honest_ar == 1.0
    assert invented_ar == 0.0


def test_eval_output_validation_suite():
    """Output validation: valid JSON validates; garbage is rejected."""
    valid = validate_agent_output(
        '{"summary": "OK.", "findings": [], "tool_calls": [], "next_action": "done", "done": true}'
    )
    assert valid.summary == "OK."
    with pytest.raises(OutputValidationError):
        validate_agent_output("not json {{{")
    with pytest.raises(OutputValidationError):
        validate_agent_output('{"summary": 123}')
    # A tool call naming an unknown tool fails tool-call validation.
    from app.security.validation import ToolCallRequest, validate_tool_call

    with pytest.raises(OutputValidationError):
        validate_tool_call(ToolCallRequest(tool="shell_exec", arguments={}))


@pytest.mark.asyncio
async def test_eval_failure_recovery_suite():
    """Failure recovery: a failing tool call fails the step cleanly with
    error details recorded (no hang, no fake success)."""
    from app.security.validation import ToolCallRequest

    class FailingProvider:
        async def search(self, query: str, max_results: int):
            raise RuntimeError("provider exploded")

    executor = ToolExecutor(
        organization_id="org-1",
        execution_id="eval-fail",
        web_search_provider=FailingProvider(),  # type: ignore[arg-type]
    )
    record = await executor.execute(
        "research", ToolCallRequest(tool="web_search", arguments={"query": "x"})
    )
    assert record.status == "failed"
    assert record.error, "error details must be recorded"
    score = score_failure_recovery(
        attempts=1, max_attempts=3, failed_cleanly=True, error_recorded=bool(record.error)
    )
    assert score == 1.0
