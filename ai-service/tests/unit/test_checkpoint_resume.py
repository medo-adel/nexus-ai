"""Checkpoint + approval-interrupt tests.

- Approval interrupt: a run that needs to send email pauses, publishes
  ``approval.requested``, waits, and resumes correctly on approve;
  reject fails it with ``approval_rejected`` and no email is sent.
- Request-modification resumes the step once with the comment; a second
  request-modification on the same step fails the execution.
- Resume-after-restart: a second runner over the SAME SQLite checkpoint
  file rehydrates the waiting run and resumes it (no restart from scratch).
"""

import asyncio
import json

import pytest
from helpers import FakeSMTP, StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver

from app.config import Settings
from app.graph.runner import ExecutionRunner, StartRequest
from app.messaging.publisher import InMemoryEventPublisher

EMAIL_APPROVAL_ID = "appr-email-1"


def _email_research_response() -> str:
    return json.dumps(
        {
            "summary": "Found the recipient; email is ready to send.",
            "findings": ["Recipient is boss@example.com."],
            "tool_calls": [
                {
                    "tool": "email",
                    "arguments": {
                        "to": ["boss@example.com"],
                        "subject": "Q4 report",
                        "body": "Here is the report.",
                        "approval_id": EMAIL_APPROVAL_ID,
                    },
                }
            ],
            "next_action": "analyst",
            "done": False,
        }
    )


def _email_supervisor_response() -> str:
    return json.dumps(
        {
            "summary": "Plan created.",
            "findings": ["research: Find facts and send the report by email."],
            "tool_calls": [],
            "next_action": "research",
            "done": False,
        }
    )


async def _wait_for(predicate, timeout: float = 20.0) -> bool:
    deadline = asyncio.get_running_loop().time() + timeout
    while asyncio.get_running_loop().time() < deadline:
        if predicate():
            return True
        await asyncio.sleep(0.05)
    return predicate()


def _runner_with_email_stub(settings: Settings | None = None, checkpointer=None):
    provider = StubLLMProvider(
        {
            "supervisor": _email_supervisor_response(),
            "research": _email_research_response(),
        }
    )
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider,
        publisher,
        settings=settings,
        checkpointer=checkpointer,
        smtp_client_factory=FakeSMTP,
    )
    return runner, publisher


@pytest.mark.asyncio
async def test_approval_interrupt_approve_resumes_and_sends():
    FakeSMTP.sent.clear()
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    runner, publisher = _runner_with_email_stub(
        settings=settings, checkpointer=MemorySaver()
    )
    record = await runner.start(
        StartRequest(
            execution_id="exec-appr",
            organization_id="org-1",
            task="Send the Q4 report by email.",
        )
    )
    assert record.task is not None
    assert await _wait_for(lambda: record.status == "waiting_approval")
    assert FakeSMTP.sent == [], "email must not send before approval"
    requested = publisher.events_of_type("approval.requested")
    assert requested, "approval.requested was not published"
    approval_id = requested[0]["data"]["approvalId"]
    ok, message = await runner.resume_approval(
        "exec-appr", approval_id, "approve", "Looks good."
    )
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert len(FakeSMTP.sent) == 1
    assert FakeSMTP.sent[0]["to"] == "boss@example.com"


@pytest.mark.asyncio
async def test_approval_interrupt_reject_fails_without_sending():
    FakeSMTP.sent.clear()
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    runner, publisher = _runner_with_email_stub(
        settings=settings, checkpointer=MemorySaver()
    )
    record = await runner.start(
        StartRequest(
            execution_id="exec-rej",
            organization_id="org-1",
            task="Send the Q4 report by email.",
        )
    )
    assert record.task is not None
    assert await _wait_for(lambda: record.status == "waiting_approval")
    requested = publisher.events_of_type("approval.requested")
    approval_id = requested[0]["data"]["approvalId"]
    ok, message = await runner.resume_approval(
        "exec-rej", approval_id, "reject", "Do not send."
    )
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "failed"
    assert record.error == "approval_rejected"
    assert FakeSMTP.sent == []


@pytest.mark.asyncio
async def test_request_modification_twice_fails_execution():
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    runner, publisher = _runner_with_email_stub(
        settings=settings, checkpointer=MemorySaver()
    )
    record = await runner.start(
        StartRequest(
            execution_id="exec-mod",
            organization_id="org-1",
            task="Send the Q4 report by email.",
        )
    )
    assert record.task is not None
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = publisher.events_of_type("approval.requested")[0]["data"][
        "approvalId"
    ]
    ok, _ = await runner.resume_approval(
        "exec-mod", approval_id, "request_modification", "Use a shorter subject."
    )
    assert ok
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id2 = publisher.events_of_type("approval.requested")[-1]["data"][
        "approvalId"
    ]
    ok, _ = await runner.resume_approval(
        "exec-mod", approval_id2, "request_modification", "Still not right."
    )
    assert ok
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "failed"
    assert record.error == "approval_rejected"


@pytest.mark.asyncio
async def test_resume_after_restart_from_sqlite_checkpoint(tmp_path):
    """Runner 1 runs to the interrupt and is discarded; runner 2 over the
    SAME SQLite file rehydrates the waiting run and resumes it."""
    FakeSMTP.sent.clear()
    db_path = str(tmp_path / "checkpoints.sqlite")
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
        checkpoint_db_path=db_path,
    )
    runner1, publisher1 = _runner_with_email_stub(settings=settings)
    async with runner1:
        record1 = await runner1.start(
            StartRequest(
                execution_id="exec-restart",
                organization_id="org-1",
                task="Send the Q4 report by email.",
            )
        )
        assert record1.task is not None
        assert await _wait_for(lambda: record1.status == "waiting_approval")
        approval_id = publisher1.events_of_type("approval.requested")[0][
            "data"
        ]["approvalId"]
    # "Restart": a brand-new runner over the same checkpoint file.
    runner2, publisher2 = _runner_with_email_stub(settings=settings)
    async with runner2:
        rehydrated = await runner2.get_or_rehydrate("exec-restart")
        assert rehydrated is not None
        assert rehydrated.status == "waiting_approval"
        assert rehydrated.pending_approval is not None
        assert rehydrated.state is not None
        # The plan steps already done are NOT re-run: only the
        # interrupted research step + the rest remain.
        done_before = [s.agent_type for s in rehydrated.state.steps]
        assert "supervisor" in done_before
        ok, message = await runner2.resume_approval(
            "exec-restart", approval_id, "approve", "OK after restart."
        )
        assert ok, message
        assert rehydrated.task is not None
        await asyncio.wait_for(rehydrated.task, timeout=30)
        assert rehydrated.status == "completed", rehydrated.error
        assert len(FakeSMTP.sent) == 1
        # Supervisor ran once, not twice (no restart from scratch).
        final_steps = [s.agent_type for s in (rehydrated.state or []).steps]  # type: ignore[union-attr]
        assert final_steps.count("supervisor") == 1
