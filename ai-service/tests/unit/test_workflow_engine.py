"""Workflow engine tests (Phase 6).

Covers the definition model (validation, templates), routing
(sequential / parallel / conditional), dependency ordering + cycle
rejection, approval interrupts (single + two-approver, approve /
reject / modify, expiry), checkpoint / resume-after-restart,
retry-without-duplication (email sent exactly once across a retry),
and cancellation mid-workflow.

All LLM calls are mocked (StubLLMProvider) and all tools are stubbed
(FakeSMTP / stub database backend) — no test here calls a live model,
a live SMTP server, a live database, or the network.
"""

from __future__ import annotations

import asyncio
import json
import logging
import uuid

import pytest
from helpers import FakeSMTP, StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver

from app.config import Settings
from app.graph import checkpoints as checkpoint_mod
from app.graph.runner import ExecutionRunner, StartRequest
from app.graph.state import AgentConfigSnapshot
from app.graph.workflow import (
    WorkflowDefinitionError,
    WorkflowStepCondition,
    evaluate_condition,
    resolve_templates,
    validate_workflow_definition,
)
from app.messaging.publisher import InMemoryEventPublisher

EMAIL_APPROVAL_ID = "appr-email-1"


async def _wait_for(predicate, timeout: float = 20.0) -> bool:
    deadline = asyncio.get_running_loop().time() + timeout
    while asyncio.get_running_loop().time() < deadline:
        if predicate():
            return True
        await asyncio.sleep(0.05)
    return predicate()


def _definition(steps, mode="sequential", **overrides):
    definition = {
        "name": "Test workflow",
        "mode": mode,
        "steps": steps,
        **overrides,
    }
    return definition


def _step(step_id, agent_type, depends_on=None, **extra):
    step = {
        "id": step_id,
        "name": f"Step {step_id}",
        "agent_type": agent_type,
        "depends_on": depends_on or [],
    }
    step.update(extra)
    return step


def _runner(provider=None, checkpointer=None, **kwargs):
    provider = provider or StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider, publisher, settings=Settings(),
        checkpointer=checkpointer or MemorySaver(), **kwargs
    )
    return runner, publisher, provider


async def _start_workflow(runner, definition, execution_id="wf-test", **kwargs):
    record = await runner.start(
        StartRequest(
            execution_id=execution_id,
            organization_id=kwargs.pop("organization_id", "org-1"),
            task=kwargs.pop("task", "Test workflow"),
            input=kwargs.pop("input", {}),
            workflow_definition=definition,
            **kwargs,
        )
    )
    return record


def _approval_id_from(publisher):
    requested = publisher.events_of_type("approval.requested")
    assert requested, "approval.requested was not published"
    return requested[0]["data"]["approvalId"]


# ---------------------------------------------------------------- validation


def test_validate_rejects_unknown_agent():
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition([_step("step-1", "not-an-agent")])
        )
    assert excinfo.value.code == "unknown_agent"


def test_validate_rejects_dependency_cycle():
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition(
                [
                    _step("step-1", "research", depends_on=["step-2"]),
                    _step("step-2", "analyst", depends_on=["step-1"]),
                ]
            )
        )
    assert excinfo.value.code == "dependency_cycle"


def test_validate_rejects_unknown_dependency():
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition([_step("step-1", "research", depends_on=["step-9"])])
        )
    assert excinfo.value.code == "unknown_dependency"


def test_validate_rejects_sequential_mode_mismatch():
    # Sequential mode needs a single chain: step-2 must depend on step-1.
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition(
                [
                    _step("step-1", "research"),
                    _step("step-2", "analyst"),  # no dependsOn -> not a chain
                ]
            )
        )
    assert excinfo.value.code == "mode_mismatch"


def test_validate_rejects_duplicate_step_id():
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition(
                [
                    _step("step-1", "research"),
                    _step("step-1", "analyst", depends_on=["step-1"]),
                ]
            )
        )
    assert excinfo.value.code == "duplicate_step_id"


def test_validate_rejects_two_approvers_without_financial_kind():
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        validate_workflow_definition(
            _definition(
                [_step("step-1", "research", requires_two_approvals=True)]
            )
        )
    assert excinfo.value.code == "invalid_step"


def test_validate_accepts_parallel_dag_and_conditional():
    definition = validate_workflow_definition(
        _definition(
            [
                _step("step-1", "research"),
                _step("step-2", "planning"),
                _step(
                    "step-3",
                    "documentation",
                    depends_on=["step-1", "step-2"],
                    condition={"step": "step-1", "field": "done", "equals": False},
                ),
            ],
            mode="parallel",
        )
    )
    assert definition.mode == "parallel"
    assert len(definition.steps) == 3


def test_resolve_templates_input_step_output_and_missing_ref():
    resolved = resolve_templates(
        {"topic": "{{input.topic}}", "research": "{{step-1.output}}"},
        {"topic": "Q4 sales"},
        {"step-1": {"findings": ["Fact."]}},
    )
    assert resolved == {"topic": "Q4 sales", "research": {"findings": ["Fact."]}}
    assert resolve_templates("Report on {{input.topic}}", {"topic": "Q4"}, {}) == "Report on Q4"
    assert (
        resolve_templates("{{step-1.output.findings.0}}", {}, {"step-1": {"findings": ["F1"]}})
        == "F1"
    )
    with pytest.raises(WorkflowDefinitionError) as excinfo:
        resolve_templates("{{input.missing}}", {}, {})
    assert excinfo.value.code == "template_error"
    with pytest.raises(WorkflowDefinitionError):
        resolve_templates("{{step-9.output}}", {}, {})


def test_evaluate_condition_matches_output_field():
    assert evaluate_condition(
        WorkflowStepCondition(step="step-1", field="done", equals=False),
        {"step-1": {"done": False}},
    )
    assert not evaluate_condition(
        WorkflowStepCondition(step="step-1", field="done", equals=True),
        {"step-1": {"done": False}},
    )


# ---------------------------------------------------------------- routing


@pytest.mark.asyncio
async def test_camel_case_contract_definition_runs_end_to_end():
    """The definition shape the .NET API sends (contract §8.1 camelCase:
    agentType, dependsOn, requiresApproval, maxRetries,
    limits.maxExecutionTimeSeconds, onApprovalExpired) must validate and
    run — the Pydantic models accept both casings (populate_by_name)."""
    runner, _, _ = _runner()
    definition = {
        "name": "Weekly report",
        "mode": "sequential",
        "steps": [
            {
                "id": "step-1",
                "name": "Research topic",
                "agentType": "research",
                "agentId": None,
                "dependsOn": [],
                "input": {"topic": "{{input.topic}}"},
                "requiresApproval": False,
                "requiresTwoApprovals": False,
                "approvalKind": "standard",
                "timeoutSeconds": 300,
                "maxRetries": 2,
            },
            {
                "id": "step-2",
                "name": "Draft report",
                "agentType": "documentation",
                "agentId": None,
                "dependsOn": ["step-1"],
                "input": {"research": "{{step-1.output}}"},
                "requiresApproval": False,
                "requiresTwoApprovals": False,
                "approvalKind": "standard",
                "timeoutSeconds": 300,
                "maxRetries": 2,
            },
        ],
        "limits": {"maxExecutionTimeSeconds": 3600, "maxIterations": 50},
        "onApprovalExpired": "Cancel",
        "requiresApproval": False,
    }
    record = await runner.start(
        StartRequest(
            execution_id="wf-camel",
            organization_id="org-1",
            task="Weekly report.",
            input={"topic": "Q4 sales"},
            workflow_definition=definition,
        )
    )
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert [s.agent_type for s in record.state.steps] == ["research", "documentation"]


@pytest.mark.asyncio
async def test_sequential_workflow_runs_in_dependency_order():
    runner, _, provider = _runner()
    definition = _definition(
        [
            _step("step-1", "research", input={"topic": "{{input.topic}}"}),
            _step(
                "step-2", "documentation", depends_on=["step-1"],
                input={"research": "{{step-1.output}}"},
            ),
            _step(
                "step-3", "reviewer", depends_on=["step-2"],
                input={"draft": "{{step-2.output}}"},
            ),
        ]
    )
    record = await _start_workflow(runner, definition, input={"topic": "Q4 sales"})
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    runtime = record.state.workflow_runtime
    assert runtime["step-1"]["status"] == "completed"
    assert runtime["step-2"]["status"] == "completed"
    assert runtime["step-3"]["status"] == "completed"
    # Step order in the recorded history follows the dependencies.
    assert [s.agent_type for s in record.state.steps] == ["research", "documentation", "reviewer"]
    # The template resolved: the documentation prompt carries the research finding.
    doc_prompts = [c["prompt"] for c in provider.calls if c["agent"] == "documentation"]
    assert doc_prompts and "Fact one from source doc-1." in doc_prompts[0]
    output = record.state.output["workflow_step_outputs"]
    assert output["step-2"]["report"] == "Report written."


@pytest.mark.asyncio
async def test_parallel_workflow_runs_independent_steps_and_joins():
    runner, _, provider = _runner()
    definition = _definition(
        [
            _step("step-1", "research"),
            _step("step-2", "planning"),
            _step("step-3", "documentation", depends_on=["step-1", "step-2"]),
        ],
        mode="parallel",
    )
    record = await _start_workflow(runner, definition)
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    runtime = record.state.workflow_runtime
    assert all(runtime[s]["status"] == "completed" for s in ("step-1", "step-2", "step-3"))
    agents = {s.agent_type for s in record.state.steps}
    assert agents == {"research", "planning", "documentation"}
    # The join step ran after both branches (its step record is last).
    assert record.state.steps[-1].agent_type == "documentation"


@pytest.mark.asyncio
async def test_conditional_step_skipped_and_skip_cascades():
    runner, _, _ = _runner()
    definition = _definition(
        [
            _step("step-1", "research"),
            # research stub output has done=False, so equals True never matches.
            _step(
                "step-2", "analyst", depends_on=["step-1"],
                condition={"step": "step-1", "field": "done", "equals": True},
            ),
            _step("step-3", "documentation", depends_on=["step-2"]),
        ],
        mode="conditional",
    )
    record = await _start_workflow(runner, definition)
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    runtime = record.state.workflow_runtime
    assert runtime["step-1"]["status"] == "completed"
    assert runtime["step-2"]["status"] == "skipped"
    assert runtime["step-3"]["status"] == "skipped"
    # Skipped steps still record a (skipped) StepRecord in the history.
    assert [(s.agent_type, s.status) for s in record.state.steps] == [
        ("research", "completed"),
        ("analyst", "skipped"),
        ("documentation", "skipped"),
    ]


@pytest.mark.asyncio
async def test_conditional_step_runs_when_condition_matches():
    runner, _, _ = _runner()
    definition = _definition(
        [
            _step("step-1", "research"),
            _step(
                "step-2", "analyst", depends_on=["step-1"],
                condition={"step": "step-1", "field": "done", "equals": False},
            ),
        ],
        mode="conditional",
    )
    record = await _start_workflow(runner, definition)
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert record.state.workflow_runtime["step-2"]["status"] == "completed"


# ---------------------------------------------------------------- approvals


@pytest.mark.asyncio
async def test_workflow_approval_interrupt_approve_resumes():
    runner, publisher, provider = _runner()
    definition = _definition(
        [
            _step("step-1", "research"),
            _step("step-2", "documentation", depends_on=["step-1"], requires_approval=True),
        ]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    # The approval step never ran its LLM call before the decision.
    assert [c["agent"] for c in provider.calls] == ["research"]
    approval_id = _approval_id_from(publisher)
    requested = publisher.events_of_type("approval.requested")[0]["data"]
    assert requested["requiredApprovals"] == 1
    ok, message = await runner.resume_approval("wf-test", approval_id, "approve", "Go.")
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert [c["agent"] for c in provider.calls] == ["research", "documentation"]


@pytest.mark.asyncio
async def test_workflow_approval_interrupt_reject_fails():
    runner, publisher, _ = _runner()
    definition = _definition(
        [_step("step-1", "research", requires_approval=True)]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = _approval_id_from(publisher)
    ok, _ = await runner.resume_approval("wf-test", approval_id, "reject", "No.")
    assert ok
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "failed"
    assert record.error == "approval_rejected"


@pytest.mark.asyncio
async def test_two_approver_financial_step_needs_two_distinct_approvers():
    runner, publisher, provider = _runner()
    definition = _definition(
        [
            _step(
                "step-1", "research", requires_approval=True,
                approval_kind="financial",
            )
        ]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    requested = publisher.events_of_type("approval.requested")[0]["data"]
    assert requested["requiredApprovals"] == 2
    assert requested["approvalKind"] == "financial"
    approval_id = requested["approvalId"]

    # First distinct approver: recorded, but the run does NOT resume.
    ok, message = await runner.resume_approval(
        "wf-test", approval_id, "approve", "OK.", approver_user_id="user-a"
    )
    assert ok, message
    assert record.status == "waiting_approval"
    assert record.task is not None and record.task.done()
    assert [c["agent"] for c in provider.calls] == []

    # The same approver again must NOT count.
    ok, message = await runner.resume_approval(
        "wf-test", approval_id, "approve", "OK again.", approver_user_id="user-a"
    )
    assert not ok
    assert "already approved" in message
    assert record.status == "waiting_approval"

    # A second, distinct approver reaches quorum: the run resumes.
    ok, message = await runner.resume_approval(
        "wf-test", approval_id, "approve", "OK.", approver_user_id="user-b"
    )
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert [c["agent"] for c in provider.calls] == ["research"]


@pytest.mark.asyncio
async def test_approval_expiry_cancel_fails_execution():
    runner, publisher, _ = _runner()
    definition = _definition(
        [_step("step-1", "research", requires_approval=True)]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    ok, _ = await runner.expire_approval("wf-test", "Cancel")
    assert ok
    assert record.status == "failed"
    assert record.error == "approval_expired"
    # A later resume is refused: expiry never auto-approves, never revives.
    ok, _ = await runner.resume_approval(
        "wf-test", _approval_id_from(publisher), "approve", "Too late."
    )
    assert not ok


@pytest.mark.asyncio
async def test_approval_expiry_pause_pauses_execution():
    runner, _, _ = _runner()
    definition = _definition(
        [_step("step-1", "research", requires_approval=True)]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    ok, _ = await runner.expire_approval("wf-test", "Pause")
    assert ok
    assert record.status == "paused"


# ---------------------------------------------------------------- retry


class _FlakyDatabaseBackend:
    """Fails the first execute call, then succeeds (transient failure)."""

    def __init__(self):
        self.calls = 0

    def execute(self, template, sql, params):
        self.calls += 1
        if self.calls == 1:
            raise RuntimeError("transient database outage")
        return [{"Status": "Completed", "Count": 3}]


def _email_then_db_response(org_id: str) -> str:
    return json.dumps(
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
                        "approval_id": EMAIL_APPROVAL_ID,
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


@pytest.mark.asyncio
async def test_retry_from_checkpoint_does_not_duplicate_email():
    FakeSMTP.sent.clear()
    org_id = str(uuid.uuid4())
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    provider = StubLLMProvider({"research": _email_then_db_response(org_id)})
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider,
        publisher,
        settings=settings,
        checkpointer=MemorySaver(),
        smtp_client_factory=FakeSMTP,
        database_backend=_FlakyDatabaseBackend(),
    )
    # maxRetries=0: the step fails on the first DB error (no internal
    # re-run), so the failure is recovered ONLY by the checkpoint retry
    # below — which is what this test proves.
    definition = _definition([_step("step-1", "research", max_retries=0)])
    record = await runner.start(
        StartRequest(
            execution_id="wf-retry",
            organization_id=org_id,
            task="Send the report.",
            workflow_definition=definition,
            agent_configs={
                "research": AgentConfigSnapshot(
                    allowed_tools=["email", "database_readonly"]
                ),
            },
        )
    )
    # The email tool interrupts for approval first.
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = _approval_id_from(publisher)
    ok, message = await runner.resume_approval("wf-retry", approval_id, "approve", "Send it.")
    assert ok, message
    # The step fails AFTER the email was sent (transient DB failure).
    assert await _wait_for(lambda: record.status == "failed", timeout=30)
    assert len(FakeSMTP.sent) == 1, "the email must have been sent exactly once so far"

    # Retry from the checkpoint: the step re-runs, the email replays.
    ok, message = await runner.retry_from_checkpoint("wf-retry")
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert len(FakeSMTP.sent) == 1, "the retried step must NOT send the email a second time"
    # The LLM ran once only: the retry rewound to the tools node, not the generate node.
    assert [c["agent"] for c in provider.calls] == ["research"]
    assert record.state.workflow_runtime["step-1"]["status"] == "completed"


class _FlakyLLMProvider(StubLLMProvider):
    """Raises for one agent for the first N generate calls, then answers."""

    def __init__(self, fail_agent: str, fail_times: int, **kwargs):
        super().__init__(**kwargs)
        self.fail_agent = fail_agent
        self.fail_times = fail_times
        self.attempts: list[str] = []

    async def generate(self, prompt, model=None, **kwargs):
        agent = self._detect_agent(prompt)
        self.attempts.append(agent)
        if agent == self.fail_agent and self.attempts.count(agent) <= self.fail_times:
            raise RuntimeError("transient LLM failure")
        return await super().generate(prompt, model=model, **kwargs)


@pytest.mark.asyncio
async def test_retry_from_checkpoint_does_not_rerun_completed_steps():
    # Research fails on all 3 generation attempts (max_retries=2), so
    # the ad-hoc run fails; the retry must NOT re-run the supervisor.
    provider = _FlakyLLMProvider("research", fail_times=3)
    runner, _, _ = _runner(provider=provider)
    record = await runner.start(
        StartRequest(execution_id="adhoc-retry", organization_id="org-1", task="Do research.")
    )
    assert await _wait_for(lambda: record.status == "failed", timeout=30)
    assert provider.attempts.count("supervisor") == 1
    assert provider.attempts.count("research") == 3
    ok, message = await runner.retry_from_checkpoint("adhoc-retry")
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert provider.attempts.count("supervisor") == 1, "the retry must not re-run the supervisor"
    assert provider.attempts.count("research") == 4


# ---------------------------------------------------------------- restart


@pytest.mark.asyncio
async def test_resume_after_restart_from_sqlite_checkpoint():
    import os
    import tempfile

    path = os.path.join(tempfile.mkdtemp(), "checkpoints.sqlite")
    settings = Settings(checkpoint_db_path=path)
    definition = _definition(
        [
            _step("step-1", "research"),
            _step("step-2", "documentation", depends_on=["step-1"], requires_approval=True),
        ]
    )
    provider1 = StubLLMProvider()
    publisher1 = InMemoryEventPublisher()
    async with checkpoint_mod.checkpointer_context(settings) as saver:
        runner1 = ExecutionRunner(
            provider1, publisher1, settings=settings, checkpointer=saver
        )
        record = await runner1.start(
            StartRequest(
                execution_id="wf-restart",
                organization_id="org-1",
                task="Restart me.",
                workflow_definition=definition,
            )
        )
        assert await _wait_for(lambda: record.status == "waiting_approval")
        assert [c["agent"] for c in provider1.calls] == ["research"]
        approval_id = _approval_id_from(publisher1)
        # --- simulated restart: a brand-new runner over the same file.
        provider2 = StubLLMProvider()
        publisher2 = InMemoryEventPublisher()
        runner2 = ExecutionRunner(
            provider2, publisher2, settings=settings, checkpointer=saver
        )
        rehydrated = await runner2.get_or_rehydrate("wf-restart")
        assert rehydrated is not None
        assert rehydrated.status == "waiting_approval"
        assert rehydrated.state.workflow_runtime["step-1"]["status"] == "completed"
        ok, message = await runner2.resume_approval(
            "wf-restart", approval_id, "approve", "Go."
        )
        assert ok, message
        await asyncio.wait_for(rehydrated.task, timeout=30)
        assert rehydrated.status == "completed", rehydrated.error
        # Only the remaining step ran after the restart — nothing restarted.
        assert [c["agent"] for c in provider2.calls] == ["documentation"]
        assert rehydrated.state.workflow_runtime["step-2"]["status"] == "completed"


@pytest.mark.asyncio
async def test_checkpoint_serde_registers_state_types(caplog):
    """SQLite checkpoints load without 'unregistered type' warnings (Phase 4 issue 2)."""
    import os
    import tempfile

    path = os.path.join(tempfile.mkdtemp(), "checkpoints.sqlite")
    settings = Settings(checkpoint_db_path=path)
    definition = _definition([_step("step-1", "research")])
    # The serde warns once per type per process: reset the seen-set so
    # this test proves the fix instead of passing because an earlier
    # test already warned.
    from langgraph.checkpoint.serde.jsonplus import _warned_unregistered_types

    _warned_unregistered_types.clear()
    with caplog.at_level(logging.WARNING):
        async with checkpoint_mod.checkpointer_context(settings) as saver:
            runner, _, _ = _runner(checkpointer=saver)
            record = await runner.start(
                StartRequest(
                    execution_id="wf-serde",
                    organization_id="org-1",
                    task="t",
                    workflow_definition=definition,
                )
            )
            await asyncio.wait_for(record.task, timeout=30)
            assert record.status == "completed"
            rehydrated = await runner.get_or_rehydrate("wf-serde")
            assert rehydrated is not None
            assert len(rehydrated.state.steps) == 1
    assert not [r for r in caplog.records if "unregistered type" in r.getMessage()]


# ---------------------------------------------------------------- cancel


@pytest.mark.asyncio
async def test_cancellation_mid_workflow_stops_and_records_cancelled():
    class _SlowProvider(StubLLMProvider):
        async def generate(self, prompt, model=None, **kwargs):
            await asyncio.sleep(10)
            return await super().generate(prompt, model=model, **kwargs)

    runner, publisher, _ = _runner(provider=_SlowProvider())
    definition = _definition([_step("step-1", "research")])
    record = await _start_workflow(runner, definition)
    await asyncio.sleep(0.5)
    ok = await runner.cancel("wf-test")
    assert ok
    await asyncio.wait_for(record.task, timeout=10)
    assert record.status == "cancelled"
    assert publisher.events_of_type("execution.cancelled"), "cancellation must be published"
    # A cancelled run cannot be resumed or retried.
    ok, _ = await runner.retry_from_checkpoint("wf-test")
    assert not ok


@pytest.mark.asyncio
async def test_cancel_waiting_approval_then_resume_refused():
    runner, publisher, _ = _runner()
    definition = _definition(
        [_step("step-1", "research", requires_approval=True)]
    )
    record = await _start_workflow(runner, definition)
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = _approval_id_from(publisher)
    ok = await runner.cancel("wf-test")
    assert ok
    assert record.status == "cancelled"
    ok, _ = await runner.resume_approval("wf-test", approval_id, "approve", "Too late.")
    assert not ok


# ---------------------------------------------------------------- duplicate LLM call


@pytest.mark.asyncio
async def test_no_duplicate_llm_call_on_approval_resume():
    """Phase 4 open issue 1: the interrupted agent's LLM call ran twice.

    With the generate/tools split, the research LLM call runs exactly
    once across the approve + resume.
    """
    FakeSMTP.sent.clear()
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    provider = StubLLMProvider(
        {
            "supervisor": json.dumps(
                {
                    "summary": "Plan created.",
                    "findings": ["research: Find facts and send the report by email."],
                    "tool_calls": [],
                    "next_action": "research",
                    "done": False,
                }
            ),
            "research": json.dumps(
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
            ),
        }
    )
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider,
        publisher,
        settings=settings,
        checkpointer=MemorySaver(),
        smtp_client_factory=FakeSMTP,
    )
    record = await runner.start(
        StartRequest(
            execution_id="exec-nodup",
            organization_id="org-1",
            task="Send the Q4 report by email.",
        )
    )
    assert await _wait_for(lambda: record.status == "waiting_approval")
    approval_id = _approval_id_from(publisher)
    ok, message = await runner.resume_approval("exec-nodup", approval_id, "approve", "OK.")
    assert ok, message
    await asyncio.wait_for(record.task, timeout=30)
    assert record.status == "completed", record.error
    assert len(FakeSMTP.sent) == 1
    assert [c["agent"] for c in provider.calls].count("research") == 1
    assert [c["agent"] for c in provider.calls].count("supervisor") == 1
