"""Workflow evaluation suites (Phase 6).

Runs defined workflows against the stub LLM and scores them with the
workflow scorers (``app/evaluation/scorers.py``):

- routing: the workflow's steps completed in the expected order;
- retry-without-duplication: a retried email step sent exactly once;
- two-approver: a financial step cannot complete with one approval
  and does complete with two distinct approvals.

These suites prove the harness + engine on the stub provider; they say
nothing about a live model (same caveat as the Phase 4 suites).
"""

from __future__ import annotations

import asyncio
import json
import uuid

import pytest
from helpers import FakeSMTP, StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver

from app.config import Settings
from app.evaluation.scorers import (
    score_workflow_retry_without_duplication,
    score_workflow_routing,
    score_workflow_two_approver,
)
from app.graph.runner import ExecutionRunner, StartRequest
from app.graph.state import AgentConfigSnapshot
from app.messaging.publisher import InMemoryEventPublisher


async def _wait_for(predicate, timeout: float = 20.0) -> bool:
    deadline = asyncio.get_running_loop().time() + timeout
    while asyncio.get_running_loop().time() < deadline:
        if predicate():
            return True
        await asyncio.sleep(0.05)
    return predicate()


class _FlakyDatabaseBackend:
    def __init__(self):
        self.calls = 0

    def execute(self, template, sql, params):
        self.calls += 1
        if self.calls == 1:
            raise RuntimeError("transient database outage")
        return [{"Status": "Completed", "Count": 3}]


@pytest.mark.asyncio
async def test_workflow_eval_routing_sequential():
    """Routing eval: sequential workflow, expected step order, score 1.0."""
    provider = StubLLMProvider()
    runner = ExecutionRunner(
        provider, InMemoryEventPublisher(), settings=Settings(), checkpointer=MemorySaver()
    )
    definition = {
        "name": "Weekly report",
        "mode": "sequential",
        "steps": [
            {"id": "step-1", "name": "Research", "agent_type": "research", "depends_on": []},
            {
                "id": "step-2", "name": "Draft", "agent_type": "documentation",
                "depends_on": ["step-1"],
            },
            {
                "id": "step-3", "name": "Review", "agent_type": "reviewer",
                "depends_on": ["step-2"],
            },
        ],
    }
    record = await runner.start(
        StartRequest(
            execution_id="eval-routing",
            organization_id="org-1",
            task="Weekly report.",
            workflow_definition=definition,
        )
    )
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    completed = [
        step_id
        for step_id, entry in record.state.workflow_runtime.items()
        if entry.get("status") == "completed"
    ]
    # Runtime dict order follows insertion (step start order).
    score = score_workflow_routing(["step-1", "step-2", "step-3"], completed)
    assert score == 1.0
    print(f"\nWorkflow eval routing: score={score:.2f}")


@pytest.mark.asyncio
async def test_workflow_eval_retry_without_duplication():
    """Retry eval: email step fails after sending, retries, sent exactly once."""
    FakeSMTP.sent.clear()
    org_id = str(uuid.uuid4())
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    provider = StubLLMProvider(
        {
            "research": json.dumps(
                {
                    "summary": "Report ready to send.",
                    "findings": ["Recipient is boss@example.com."],
                    "tool_calls": [
                        {
                            "tool": "email",
                            "arguments": {
                                "to": ["boss@example.com"],
                                "subject": "Q4 report",
                                "body": "Here is the report.",
                                "approval_id": "appr-email-1",
                            },
                        },
                        {
                            "tool": "database_readonly",
                            "arguments": {
                                "template": "count_executions_by_status",
                                "parameters": {"organization_id": org_id, "status": "Completed"},
                            },
                        },
                    ],
                    "next_action": "done",
                    "done": True,
                }
            )
        }
    )
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider,
        publisher,
        settings=settings,
        checkpointer=MemorySaver(),
        smtp_client_factory=FakeSMTP,
        database_backend=_FlakyDatabaseBackend(),
    )
    definition = {
        "name": "Send report",
        "mode": "sequential",
        "steps": [
            {
                "id": "step-1", "name": "Send", "agent_type": "research",
                "depends_on": [], "max_retries": 0,
            }
        ],
    }
    record = await runner.start(
        StartRequest(
            execution_id="eval-retry",
            organization_id=org_id,
            task="Send the report.",
            workflow_definition=definition,
            agent_configs={
                "research": AgentConfigSnapshot(allowed_tools=["email", "database_readonly"])
            },
        )
    )
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = publisher.events_of_type("approval.requested")[0]["data"]["approvalId"]
    ok, _ = await runner.resume_approval("eval-retry", approval_id, "approve", "Send it.")
    assert ok
    assert await _wait_for(lambda: record.status == "failed", timeout=30)
    ok, message = await runner.retry_from_checkpoint("eval-retry")
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    score = score_workflow_retry_without_duplication(side_effect_count=len(FakeSMTP.sent))
    assert score == 1.0
    print(
        f"\nWorkflow eval retry-without-duplication: "
        f"emails sent={len(FakeSMTP.sent)} score={score:.2f}"
    )


@pytest.mark.asyncio
async def test_workflow_eval_two_approver():
    """Two-approver eval: one approval cannot complete the step; two can."""
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider, publisher, settings=Settings(), checkpointer=MemorySaver()
    )
    definition = {
        "name": "Pay supplier",
        "mode": "sequential",
        "steps": [
            {
                "id": "step-1",
                "name": "Approve payment",
                "agent_type": "research",
                "depends_on": [],
                "requires_approval": True,
                "approval_kind": "financial",
            }
        ],
    }
    record = await runner.start(
        StartRequest(
            execution_id="eval-two-approver",
            organization_id="org-1",
            task="Pay the supplier.",
            workflow_definition=definition,
        )
    )
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = publisher.events_of_type("approval.requested")[0]["data"]["approvalId"]
    ok, _ = await runner.resume_approval(
        "eval-two-approver", approval_id, "approve", "OK.", approver_user_id="user-a"
    )
    assert ok
    completed_with_one = record.status == "completed"
    assert not completed_with_one, "one approval must not complete a financial step"
    ok, _ = await runner.resume_approval(
        "eval-two-approver", approval_id, "approve", "OK.", approver_user_id="user-b"
    )
    assert ok
    await asyncio.wait_for(record.task, timeout=30)
    completed_with_two = record.status == "completed"
    score = score_workflow_two_approver(
        completed_with_one_approval=completed_with_one,
        completed_with_two_approvals=completed_with_two,
    )
    assert score == 1.0
    print(f"\nWorkflow eval two-approver: score={score:.2f}")
