"""Execution runner — drives the graph, interrupts, events, resume.

Responsibilities:

- Start: build the executor (server-side tool guards for this run),
  compile the graph over the checkpointer, invoke it, and publish
  events (``execution.started``, step events, ``execution.completed`` /
  ``execution.failed``) through the publisher.
- Approval interrupt: when the graph returns with ``__interrupt__``,
  publish ``approval.requested`` and keep the run in ``waiting_approval``
  (the checkpoint holds the state; nothing hangs, nothing auto-approves).
- Resume: ``resume_approval`` applies the .NET decision. Approve (or a
  first request-modification, which re-runs the step once with the
  comment as input) resumes the graph with ``Command(resume=...)``.
  Reject — or a second request-modification on the same step — fails
  the execution with ``approval_rejected``.
- Cancel: cancels the running task; the execution is marked cancelled.
- Resume-after-restart: the runner re-opens the same SQLite checkpointer
  and invokes the same thread id; LangGraph restores the state.

The runner keeps an in-memory registry of runs (status, latest state,
pending approval, published-step count). The .NET API is the system of
record — it persists the events this runner publishes.
"""

from __future__ import annotations

import asyncio
import uuid
from dataclasses import dataclass, field

from langgraph.types import Command

from app.config import Settings, get_settings
from app.graph import checkpoints as checkpoint_mod
from app.graph.builder import build_graph
from app.graph.state import AgentConfigSnapshot, GraphState
from app.graph.workflow import (
    WorkflowDefinitionError,
    validate_workflow_definition,
    workflow_is_complete,
)
from app.graph.workflow_builder import build_workflow_graph
from app.llm.provider import LLMProvider
from app.messaging.publisher import EventPublisher
from app.tools import database as db_tool
from app.tools.executor import ToolExecutor


@dataclass
class RunRecord:
    """In-memory record of one execution run."""

    execution_id: str
    organization_id: str
    status: str = "queued"
    state: GraphState | None = None
    task: asyncio.Task | None = None
    pending_approval: dict | None = None
    published_steps: int = 0
    error: str | None = None
    correlation_id: str = ""
    # Phase 6: distinct approver user ids recorded for the pending
    # two-approver interrupt (the .NET approval history is the durable
    # record; this is the runner's in-memory view for the resume gate).
    approvals_received: list[str] = field(default_factory=list)
    # Phase 6: recorded side-effect outcomes for this run (executor
    # idempotency store). Seeded from the checkpoint on retry/rehydrate
    # and persisted back after each graph invocation.
    idempotency_store: dict = field(default_factory=dict)


@dataclass
class StartRequest:
    """Parameters for starting one execution."""

    execution_id: str
    organization_id: str
    user_id: str = ""
    task: str = ""
    input: dict = field(default_factory=dict)
    language: str = "ar"
    agent_configs: dict[str, AgentConfigSnapshot] = field(default_factory=dict)
    approved_approvals: list[str] = field(default_factory=list)
    max_iterations: int = 50
    max_execution_seconds: int = 3600
    correlation_id: str = ""
    # Phase 6: raw workflow definition dict (validated by the runner);
    # None starts the ad-hoc 9-agent graph (Phase 4 behaviour).
    workflow_definition: dict | None = None


class ExecutionRunner:
    """Drives graph executions (one asyncio task per execution)."""

    def __init__(
        self,
        provider: LLMProvider,
        publisher: EventPublisher,
        settings: Settings | None = None,
        checkpointer: object | None = None,
        web_search_provider: object | None = None,
        smtp_client_factory: object | None = None,
        database_backend: object | None = None,
        retriever: object | None = None,
    ) -> None:
        self._provider = provider
        self._publisher = publisher
        self._settings = settings or get_settings()
        # Phase 5: RAG retriever (Research node only). None means
        # knowledge questions fail honestly with retrieval_unavailable.
        self._retriever = retriever
        # Tests pass a MemorySaver directly; production passes None and
        # the runner opens the SQLite checkpointer in __aenter__.
        self._checkpointer = checkpointer
        self._owns_checkpointer = checkpointer is None
        self._checkpointer_cm: object | None = None
        # Tool backends (tests inject stubs; production uses the defaults).
        self._web_search_provider = web_search_provider
        self._smtp_client_factory = smtp_client_factory
        self._database_backend = database_backend
        self.runs: dict[str, RunRecord] = {}

    async def __aenter__(self) -> "ExecutionRunner":
        if self._owns_checkpointer:
            self._checkpointer_cm = checkpoint_mod.checkpointer_context(self._settings)
            self._checkpointer = await self._checkpointer_cm.__aenter__()  # type: ignore[union-attr]
        return self

    async def __aexit__(self, *exc: object) -> None:
        if self._checkpointer_cm is not None:
            await self._checkpointer_cm.__aexit__(*(exc or (None, None, None)))  # type: ignore[union-attr]
            self._checkpointer_cm = None

    def set_provider(self, provider: LLMProvider) -> None:
        """Swap the LLM provider (used by the API route so tests can inject
        a stub provider without rebuilding the runner)."""
        self._provider = provider

    def set_retriever(self, retriever: object | None) -> None:
        """Swap the RAG retriever (used by the API route / lifespan)."""
        self._retriever = retriever

    # -- public API -----------------------------------------------------
    async def start(self, request: StartRequest) -> RunRecord:
        """Accept an execution (202 semantics): register + run in background."""
        record = RunRecord(
            execution_id=request.execution_id,
            organization_id=request.organization_id,
            status="queued",
            correlation_id=request.correlation_id or str(uuid.uuid4()),
        )
        self.runs[request.execution_id] = record
        await self._publish(
            "execution.started",
            request,
            {"status": "queued", "input": request.input},
        )
        record.task = asyncio.create_task(self._run(request, record))
        return record

    def get(self, execution_id: str) -> RunRecord | None:
        return self.runs.get(execution_id)

    async def get_or_rehydrate(self, execution_id: str) -> RunRecord | None:
        """Return the run record, rebuilding it from the checkpoint when
        this process did not start the run (resume-after-restart).

        The checkpoint is the durable truth: if it holds state for the
        thread id, the run is rehydrated (status, state, pending
        approval, already-published step count) so it can be inspected,
        resumed, or cancelled without restarting from scratch.
        """
        record = self.runs.get(execution_id)
        if record is not None:
            return record
        if self._checkpointer is None:
            return None
        probe = build_graph(
            self._provider,
            ToolExecutor(
                organization_id="",
                execution_id=execution_id,
                settings=self._settings,
            ),
            self._checkpointer,
        )
        config = checkpoint_mod.thread_config(execution_id)
        snapshot = await probe.aget_state(config)
        if not snapshot.values:
            return None
        # The checkpoint's pending tasks (interrupts) are only visible
        # through a graph that HAS the interrupted node: a workflow run
        # interrupted in wf_step-2 is invisible to the ad-hoc probe, so
        # re-read through the workflow graph when the state carries a
        # definition.
        state = GraphState.model_validate(snapshot.values)
        if state.workflow_definition:
            probe = build_workflow_graph(
                state.workflow_definition,
                self._provider,
                ToolExecutor(
                    organization_id=state.organization_id,
                    execution_id=execution_id,
                    settings=self._settings,
                ),
                self._checkpointer,
                self._retriever,
            )
            snapshot = await probe.aget_state(config)
            if snapshot.values:
                state = GraphState.model_validate(snapshot.values)
        record = RunRecord(
            execution_id=execution_id,
            organization_id=state.organization_id,
            status=state.status,
            state=state,
            published_steps=len(state.steps),
        )
        for task in snapshot.tasks or []:
            for interrupt in task.interrupts or []:
                value = interrupt.value if hasattr(interrupt, "value") else interrupt
                if isinstance(value, dict):
                    record.pending_approval = dict(value)
                else:
                    record.pending_approval = {"summary": str(value)}
                record.status = "waiting_approval"
        self.runs[execution_id] = record
        return record

    async def cancel(self, execution_id: str) -> bool:
        """Cancel a running execution (task cancelled; status recorded)."""
        record = await self.get_or_rehydrate(execution_id)
        if record is None:
            return False
        if record.task is not None and not record.task.done():
            record.task.cancel()
        record.status = "cancelled"
        await self._publish(
            "execution.cancelled",
            _request_from_record(record),
            {"status": "cancelled", "reason": "Cancelled."},
        )
        return True

    async def resume_approval(
        self,
        execution_id: str,
        approval_id: str,
        decision: str,
        comment: str = "",
        approver_user_id: str = "",
        approvals_received_count: int | None = None,
    ) -> tuple[bool, str]:
        """Apply a .NET approval decision to a waiting execution.

        Returns (ok, message). Reject (or a second request-modification)
        fails the execution; approve / first modification resumes it.

        Phase 6 — two approvers: when the pending approval needs 2
        distinct approvers (financial / delete steps), the FIRST distinct
        approval does NOT resume the graph — the run stays
        ``waiting_approval`` until a second, DIFFERENT approver decides.
        The same user approving twice is refused (it must not count).
        The .NET API is the durable authority (its approval history
        blocks a repeat approver before this is ever called); this
        runner check is defence-in-depth, and ``approvals_received_count``
        (from .NET, when supplied) is trusted over the in-memory list
        after a runner restart.
        """
        record = await self.get_or_rehydrate(execution_id)
        if record is None or record.status != "waiting_approval":
            return False, "Execution is not waiting for an approval."
        if record.pending_approval is None:
            return False, "No pending approval for this execution."
        if decision not in ("approve", "reject", "request_modification"):
            return False, f"Unknown decision: {decision!r}."

        state = record.state
        modifications = (state.modification_requests if state else 0)
        # Ids the executor must recognise as approved: the approval
        # record id AND the id the tool call itself carried (if any).
        # The pending dict may be the enriched form (both keys) or the
        # raw interrupt payload (approval_id IS the tool call's id),
        # so collect every id it carries.
        pending = record.pending_approval or {}
        approved_ids = [approval_id]
        for key in ("requested_approval_id", "approval_id"):
            value = pending.get(key)
            if value and str(value) not in approved_ids:
                approved_ids.append(str(value))

        required = int(pending.get("required_approvals") or 1)
        if decision == "approve" and required > 1:
            received = list(record.approvals_received)
            if approvals_received_count is not None:
                # .NET is the durable record (survives a runner
                # restart, when this list is empty): trust its count,
                # but still enforce distinctness from the user ids we
                # do know.
                if approver_user_id and approver_user_id in received:
                    return False, "This approver has already approved."
                if approvals_received_count >= required:
                    pass  # quorum already reached on the .NET side
                elif approvals_received_count + 1 < required:
                    if approver_user_id:
                        received.append(approver_user_id)
                    record.approvals_received = received
                    return True, (
                        f"Approval recorded ({approvals_received_count + 1} of "
                        f"{required}); waiting for another approver."
                    )
                # else: this decision reaches quorum — fall through.
            else:
                if approver_user_id and approver_user_id in received:
                    return False, "This approver has already approved."
                if approver_user_id:
                    received.append(approver_user_id)
                record.approvals_received = received
                if len(received) < required:
                    return True, (
                        f"Approval recorded ({len(received)} of {required}); "
                        "waiting for another approver."
                    )
                # else: quorum reached — fall through and resume.
        if decision == "request_modification" and modifications >= 1:
            # Second modification request on the same step: fail (contract §13.2).
            decision = "reject"
            comment = comment or "Second modification request — execution failed per contract."
        if decision == "reject":
            record.status = "failed"
            record.error = "approval_rejected"
            await self._publish(
                "execution.failed",
                _request_from_record(record),
                {
                    "status": "failed",
                    "error": {
                        "code": "approval_rejected",
                        "message": comment or "The approval was rejected.",
                    },
                },
            )
            return True, "Execution failed: approval rejected."
        if decision == "request_modification":
            # Re-run the step once with the comment as input.
            record.status = "running"
            record.pending_approval = None
            config = checkpoint_mod.thread_config(execution_id)
            app = self._compiled_for(record)[0]
            current = await app.aget_state(config)
            current_approved = list((current.values or {}).get("approved_approvals") or [])
            for approved_id in approved_ids:
                if approved_id not in current_approved:
                    current_approved.append(approved_id)
            await app.aupdate_state(
                config,
                {
                    "notes": [f"Requested modification: {comment}"],
                    "modification_requests": modifications + 1,
                    "approved_approvals": current_approved,
                },
            )
            record.state = GraphState.model_validate(
                (await app.aget_state(config)).values
            )
            record.task = asyncio.create_task(
                self._resume(record, {"decision": "approve", "modification": comment})
            )
            return True, "Execution resumed with the requested modification."
        # approve (quorum reached for two-approver, or single approver)
        record.status = "running"
        record.pending_approval = None
        record.approvals_received = []
        config = checkpoint_mod.thread_config(execution_id)
        app = self._compiled_for(record)[0]
        current = await app.aget_state(config)
        current_approved = list((current.values or {}).get("approved_approvals") or [])
        for approved_id in approved_ids:
            if approved_id not in current_approved:
                current_approved.append(approved_id)
        await app.aupdate_state(config, {"approved_approvals": current_approved})
        record.state = GraphState.model_validate(
            (await app.aget_state(config)).values
        )
        record.task = asyncio.create_task(
            self._resume(record, {"decision": "approve"})
        )
        return True, "Execution resumed."

    async def expire_approval(self, execution_id: str, outcome: str) -> tuple[bool, str]:
        """Apply an approval-expiry outcome to a waiting execution.

        ``outcome`` is ``Cancel`` (the execution fails with
        ``approval_expired`` — the Phase 4 default) or ``Pause`` (the
        execution is paused; the approval is gone, so resuming it
        requires a fresh execution — see the Phase 6 handover). Never
        auto-approves, never hangs.
        """
        record = await self.get_or_rehydrate(execution_id)
        if record is None:
            return False, "Unknown execution."
        if record.status not in ("waiting_approval", "paused"):
            return False, f"Execution is not waiting for an approval (status: {record.status})."
        if outcome == "Pause":
            record.status = "paused"
            record.pending_approval = None
            await self._publish(
                "execution.paused",
                _request_from_record(record),
                {"status": "paused", "reason": "Approval expired (on_approval_expired=Pause)."},
            )
            return True, "Execution paused: approval expired."
        record.status = "failed"
        record.error = "approval_expired"
        record.pending_approval = None
        await self._publish(
            "execution.failed",
            _request_from_record(record),
            {
                "status": "failed",
                "error": {
                    "code": "approval_expired",
                    "message": "The approval expired after 24 hours with no decision.",
                },
            },
        )
        return True, "Execution failed: approval expired."

    async def retry_from_checkpoint(self, execution_id: str) -> tuple[bool, str]:
        """Retry a failed execution FROM ITS LAST CHECKPOINT (Phase 6).

        Supersedes the Phase 4 from-start retry (recorded in ADR-012):
        the graph rewinds to the checkpoint just before the node that
        produced the failed step and re-runs from there — completed
        steps are NOT re-run, and side effects recorded in the
        checkpoint's ``side_effect_outcomes`` replay instead of
        re-executing. Returns (ok, message); the caller (.NET retry
        handler / ``execution.retry`` command) falls back to a from-start
        re-run only when this reports False.
        """
        record = await self.get_or_rehydrate(execution_id)
        if record is None:
            return False, "Unknown execution."
        if record.task is not None and not record.task.done():
            return False, "Execution is already running."
        if record.status != "failed":
            return False, f"Only failed executions may be retried (status: {record.status})."
        state = record.state
        if state is None:
            return False, "No checkpointed state to resume from."
        app, _executor = self._compiled_for(record)
        config = checkpoint_mod.thread_config(execution_id)
        resume_config = config
        failed_steps = [s for s in state.steps if s.status == "failed"]
        if failed_steps:
            target = await self._rewind_config_async(app, config, state, failed_steps[-1])
            if target is not None:
                resume_config = target
        record.status = "running"
        record.error = None
        record.task = asyncio.create_task(
            self._resume_from_checkpoint(record, resume_config)
        )
        return True, "Execution retrying from its last checkpoint."

    async def _rewind_config_async(
        self, app, config: dict, state: GraphState, failed_step
    ) -> dict | None:
        node_name = self._node_for_failed_step(state, failed_step)
        if node_name is None:
            return None
        failed_step_id = failed_step.step_id
        async for snapshot in app.aget_state_history(config):
            next_nodes = set(snapshot.next or [])
            if node_name not in next_nodes:
                continue
            values = snapshot.values or {}
            steps = values.get("steps") or []
            step_ids = {
                (s.get("step_id") if isinstance(s, dict) else getattr(s, "step_id", None))
                for s in steps
            }
            if failed_step_id in step_ids:
                continue
            if not (snapshot.config or {}).get("configurable", {}).get("checkpoint_id"):
                continue
            # The snapshot's own config (thread_id + checkpoint_ns +
            # checkpoint_id) — rebuilding it from parts drops
            # checkpoint_ns and LangGraph refuses the config.
            return dict(snapshot.config)
        return None

    @staticmethod
    def _node_for_failed_step(state: GraphState, failed_step) -> str | None:
        """Graph node that produced the failed step record.

        Workflow runs: ``wf_<step-id>`` (generate node) or
        ``wf_<step-id>_tools`` (tools node, when the failure is a tool
        failure). Ad-hoc runs: the agent's generate/tools node. The
        workflow step id rides on the record's output
        (``workflow_step_id``); the node kind comes from the record's
        step type (``ToolCall`` failures happened in the tools node).
        """
        output = failed_step.output or {}
        workflow_step_id = output.get("workflow_step_id")
        is_tool_failure = failed_step.step_type == "ToolCall"
        if workflow_step_id:
            suffix = "_tools" if is_tool_failure else ""
            return f"wf_{workflow_step_id}{suffix}"
        agent = failed_step.agent_type
        if not agent:
            return None
        return f"{agent}_tools" if is_tool_failure else agent

    # -- internals ------------------------------------------------------
    def _compiled_for(self, record: RunRecord):
        """(Compiled graph, executor) for a run.

        Workflow runs compile the graph from the definition stored on
        the run's state (so a resume-after-restart rebuilds the same
        workflow graph); ad-hoc runs use the single 9-agent graph.
        """
        executor = self._executor_for(record)
        state = record.state
        definition = state.workflow_definition if state is not None else None
        if definition:
            return (
                build_workflow_graph(
                    definition, self._provider, executor, self._checkpointer, self._retriever
                ),
                executor,
            )
        return (
            build_graph(self._provider, executor, self._checkpointer, self._retriever),
            executor,
        )

    def _executor_for(self, record: RunRecord) -> ToolExecutor:
        state = record.state
        allowed: dict[str, set[str]] = {}
        if state is not None:
            for agent_type, cfg in state.agent_configs.items():
                if cfg.allowed_tools:
                    allowed[agent_type] = set(cfg.allowed_tools)
        approved = set(state.approved_approvals) if state else set()
        backend = None
        if self._database_backend is not None:
            backend = self._database_backend
        elif self._settings.sqlserver_connection:
            backend = db_tool.SqlServerBackend(self._settings.sqlserver_connection)
        # Phase 6: seed the idempotency store from the checkpoint's
        # recorded outcomes (a retry replays them instead of re-sending).
        # The store object lives on the record so _handle_result can
        # persist new outcomes back to the checkpoint.
        if state is not None and state.side_effect_outcomes:
            record.idempotency_store.update(
                {
                    k: v
                    for k, v in state.side_effect_outcomes.items()
                    if k not in record.idempotency_store
                }
            )
        return ToolExecutor(
            organization_id=record.organization_id,
            execution_id=record.execution_id,
            agent_allowed_tools=allowed,
            approved_approvals=approved,
            settings=self._settings,
            database_backend=backend,
            web_search_provider=self._web_search_provider,  # type: ignore[arg-type]
            smtp_client_factory=self._smtp_client_factory,
            idempotency_store=record.idempotency_store,
        )

    async def _run(self, request: StartRequest, record: RunRecord) -> None:
        record.status = "running"
        # Phase 6: the run's executor owns the idempotency store (shared
        # with the record so _handle_result can persist it).
        executor = ToolExecutor(
            organization_id=request.organization_id,
            execution_id=request.execution_id,
            agent_allowed_tools={
                agent: set(cfg.allowed_tools)
                for agent, cfg in request.agent_configs.items()
                if cfg.allowed_tools
            },
            approved_approvals=set(request.approved_approvals),
            settings=self._settings,
            database_backend=(
                self._database_backend
                if self._database_backend is not None
                else (
                    db_tool.SqlServerBackend(self._settings.sqlserver_connection)
                    if self._settings.sqlserver_connection
                    else None
                )
            ),
            web_search_provider=self._web_search_provider,  # type: ignore[arg-type]
            smtp_client_factory=self._smtp_client_factory,
            idempotency_store=record.idempotency_store,
        )
        # Phase 6: a workflow definition builds the workflow graph;
        # anything else runs the ad-hoc 9-agent graph (Phase 4).
        definition = None
        max_iterations = request.max_iterations
        max_execution_seconds = request.max_execution_seconds
        if request.workflow_definition is not None:
            try:
                definition = validate_workflow_definition(request.workflow_definition)
            except WorkflowDefinitionError as exc:
                record.status = "failed"
                record.error = f"{exc.code}: {exc.message}"
                await self._publish(
                    "execution.failed",
                    request,
                    {
                        "status": "failed",
                        "error": {"code": exc.code, "message": exc.message},
                    },
                )
                return
            max_iterations = definition.limits.max_iterations
            max_execution_seconds = definition.limits.max_execution_seconds
        if definition is not None:
            app = build_workflow_graph(
                definition, self._provider, executor, self._checkpointer, self._retriever
            )
        else:
            app = build_graph(self._provider, executor, self._checkpointer, self._retriever)
        initial = GraphState(
            execution_id=request.execution_id,
            organization_id=request.organization_id,
            user_id=request.user_id,
            language=request.language,
            task=request.task,
            input=dict(request.input),
            agent_configs=dict(request.agent_configs),
            approved_approvals=list(request.approved_approvals),
            max_iterations=max_iterations,
            max_execution_seconds=max_execution_seconds,
            workflow_definition=(
                definition.model_dump(mode="json") if definition is not None else None
            ),
            workflow_started_at=_now_iso(),
        )
        record.state = initial
        config = checkpoint_mod.thread_config(request.execution_id)
        try:
            result = await app.ainvoke(initial.model_dump(), config)
        except asyncio.CancelledError:
            record.status = "cancelled"
            return
        except Exception as exc:  # noqa: BLE001 — a graph crash is a failed execution, not a lost one.
            record.status = "failed"
            record.error = f"{type(exc).__name__}: {exc}"
            await self._publish(
                "execution.failed",
                request,
                {
                    "status": "failed",
                    "error": {"code": "step_failed", "message": record.error},
                },
            )
            return
        await self._handle_result(request, record, result, app, config, executor)

    async def _resume(
        self, record: RunRecord, resume_value: dict
    ) -> None:
        app, executor = self._compiled_for(record)
        config = checkpoint_mod.thread_config(record.execution_id)
        try:
            result = await app.ainvoke(Command(resume=resume_value), config)
        except asyncio.CancelledError:
            record.status = "cancelled"
            return
        except Exception as exc:  # noqa: BLE001 — see _run.
            record.status = "failed"
            record.error = f"{type(exc).__name__}: {exc}"
            await self._publish(
                "execution.failed",
                _request_from_record(record),
                {
                    "status": "failed",
                    "error": {"code": "step_failed", "message": record.error},
                },
            )
            return
        await self._handle_result(
            _request_from_record(record), record, result, app, config, executor
        )

    async def _resume_from_checkpoint(
        self, record: RunRecord, resume_config: dict
    ) -> None:
        """Retry path: re-invoke the graph from a checkpoint (no fresh input).

        LangGraph restores the state from ``resume_config`` and continues
        from the node after it — which, after the rewind in
        ``retry_from_checkpoint``, is the node that produced the failed
        step. Completed steps are not re-run. The failed step's
        ``status: failed`` is cleared first so the run does not end as
        failed the moment the graph returns.
        """
        app, executor = self._compiled_for(record)
        try:
            await app.aupdate_state(
                resume_config,
                {"status": "running", "error_code": None, "error_message": None},
            )
            result = await app.ainvoke(None, resume_config)
        except asyncio.CancelledError:
            record.status = "cancelled"
            return
        except Exception as exc:  # noqa: BLE001 — see _run.
            record.status = "failed"
            record.error = f"{type(exc).__name__}: {exc}"
            await self._publish(
                "execution.failed",
                _request_from_record(record),
                {
                    "status": "failed",
                    "error": {"code": "step_failed", "message": record.error},
                },
            )
            return
        config = checkpoint_mod.thread_config(record.execution_id)
        await self._handle_result(
            _request_from_record(record), record, result, app, config, executor
        )

    async def _handle_result(
        self, request: StartRequest, record: RunRecord, result: dict, app, config, executor=None
    ) -> None:
        interrupts = result.get("__interrupt__") or []
        state = await app.aget_state(config)
        if state.values:
            record.state = GraphState.model_validate(state.values)
        # Phase 6: persist recorded side-effect outcomes to the
        # checkpoint (only when no interrupt is pending — updating state
        # while an interrupt is pending clears the interrupt task).
        # The next retry/rehydration seeds its executor from these.
        if not interrupts and executor is not None and record.state is not None:
            new_outcomes = {
                key: value
                for key, value in executor.idempotency_store.items()
                if key not in record.state.side_effect_outcomes
            }
            if new_outcomes:
                merged = dict(record.state.side_effect_outcomes)
                merged.update(new_outcomes)
                try:
                    await app.aupdate_state(config, {"side_effect_outcomes": merged})
                    record.state = GraphState.model_validate(
                        (await app.aget_state(config)).values
                    )
                except Exception:  # noqa: BLE001, S110 — persistence is best-effort; the run's outcome stands.
                    pass
        await self._publish_new_steps(request, record)
        if interrupts:
            first = interrupts[0]
            interrupt_value = first.value if hasattr(first, "value") else first
            if not isinstance(interrupt_value, dict):
                interrupt_value = {"summary": str(interrupt_value)}
            approval_id = str(uuid.uuid4())
            interrupt_value = dict(interrupt_value)
            # Keep the id the tool call carried (if any) under its own key:
            # the executor recognises THAT id as approved, while the
            # approval record itself carries the event's approvalId.
            if interrupt_value.get("approval_id"):
                interrupt_value["requested_approval_id"] = interrupt_value.get("approval_id")
            interrupt_value["approval_id"] = approval_id
            record.status = "waiting_approval"
            record.pending_approval = interrupt_value
            record.approvals_received = []
            # NOTE: do NOT aupdate_state here — updating the checkpoint
            # state while an interrupt is pending clears the interrupt
            # task, so a later rehydration would lose "waiting_approval".
            # The enriched pending lives on the record in-memory; a
            # rehydrated run reads the raw interrupt payload from the
            # checkpoint tasks, and resume_approval collects both ids
            # from whichever form it finds.
            await self._publish(
                "approval.requested",
                request,
                {
                    "approvalId": approval_id,
                    "executionId": request.execution_id,
                    "status": "pending",
                    "stepName": interrupt_value.get("step_name")
                    or interrupt_value.get("agent_type", ""),
                    "agentType": interrupt_value.get("agent_type", ""),
                    "stepId": interrupt_value.get("step_id"),
                    # Phase 6: the .NET side creates the approval with
                    # this many required approvers (2 for financial /
                    # delete steps) — the event is how it learns the
                    # count and the kind.
                    "requiredApprovals": int(interrupt_value.get("required_approvals") or 1),
                    "approvalKind": interrupt_value.get("approval_kind", "standard"),
                    "expiresAt": _iso_in_hours(24),
                    "payload": {
                        "summary": interrupt_value.get("summary", "Approval required."),
                        "details": interrupt_value,
                    },
                },
            )
            return
        final = record.state
        # Phase 6: a workflow run whose graph ended with steps still
        # pending (deadlock / no ready steps) is a failure, not a
        # completion — the contract's "complete" means every step
        # completed, failed, or skipped.
        if final is not None and final.workflow_definition:
            try:
                definition = validate_workflow_definition(final.workflow_definition)
            except WorkflowDefinitionError:
                definition = None
            if definition is not None and not workflow_is_complete(
                definition, final.workflow_runtime or {}
            ):
                if final.status != "failed":
                    record.status = "failed"
                    record.error = "workflow_incomplete"
                    await self._publish(
                        "execution.failed",
                        request,
                        {
                            "status": "failed",
                            "error": {
                                "code": "workflow_incomplete",
                                "message": "The workflow ended with steps still pending.",
                            },
                            "tokenUsage": _token_usage(final),
                        },
                    )
                    return
            if final is not None:
                final.output = {
                    "workflow_step_outputs": {
                        step_id: entry.get("output", {})
                        for step_id, entry in (final.workflow_runtime or {}).items()
                    },
                    "workflow_step_status": {
                        step_id: entry.get("status", "")
                        for step_id, entry in (final.workflow_runtime or {}).items()
                    },
                }
        if final is not None and final.status == "failed":
            record.status = "failed"
            record.error = final.error_code or "step_failed"
            await self._publish(
                "execution.failed",
                request,
                {
                    "status": "failed",
                    "error": {
                        "code": final.error_code or "step_failed",
                        "message": final.error_message or "A step failed.",
                    },
                    "tokenUsage": _token_usage(final),
                },
            )
            return
        record.status = "completed"
        await self._publish(
            "execution.completed",
            request,
            {
                "status": "completed",
                "output": dict(final.output) if final else {},
                "tokenUsage": _token_usage(final) if final else _token_usage(None),
                "costEstimate": {"amount": 0, "currency": "USD", "basis": "local-compute"},
            },
        )

    async def _publish_new_steps(self, request: StartRequest, record: RunRecord) -> None:
        state = record.state
        if state is None:
            return
        for step in state.steps[record.published_steps :]:
            event = (
                "execution.step.completed"
                if step.status == "completed"
                else "execution.step.failed"
            )
            payload: dict = {
                "executionId": request.execution_id,
                "stepId": step.step_id,
                "stepName": f"{step.agent_type} step",
                "agentType": step.agent_type,
                "status": step.status,
                "output": step.output,
                "tokenUsage": {
                    "promptTokens": step.prompt_tokens,
                    "completionTokens": step.completion_tokens,
                    "totalTokens": step.prompt_tokens + step.completion_tokens,
                },
            }
            if step.status == "failed":
                payload["error"] = {
                    "code": step.error_code or "step_failed",
                    "message": step.error_message or "Step failed.",
                }
            await self._publish(event, request, payload)
            record.published_steps += 1

    async def _publish(
        self, event_type: str, request: StartRequest, data: dict
    ) -> None:
        try:
            await self._publisher.publish(
                event_type,
                {
                    "organizationId": request.organization_id,
                    "executionId": request.execution_id,
                    "userId": request.user_id or None,
                    "correlationId": request.correlation_id,
                    "data": data,
                },
            )
        except Exception:  # noqa: BLE001, S110 — event loss is logged by the publisher; the run continues.
            pass


def _request_from_record(record: RunRecord) -> StartRequest:
    state = record.state
    return StartRequest(
        execution_id=record.execution_id,
        organization_id=record.organization_id,
        user_id=state.user_id if state else "",
        task=state.task if state else "",
        correlation_id=record.correlation_id,
    )


def _token_usage(state: GraphState | None) -> dict:
    if state is None:
        return {"promptTokens": 0, "completionTokens": 0, "totalTokens": 0}
    return {
        "promptTokens": state.token_usage.prompt_tokens,
        "completionTokens": state.token_usage.completion_tokens,
        "totalTokens": state.token_usage.total_tokens,
    }


def _iso_in_hours(hours: int) -> str:
    from datetime import datetime, timedelta, timezone

    return (datetime.now(timezone.utc) + timedelta(hours=hours)).isoformat()


def _now_iso() -> str:
    from datetime import datetime, timezone

    return datetime.now(timezone.utc).isoformat()
