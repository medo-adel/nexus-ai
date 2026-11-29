"""Workflow graph — build a LangGraph from a workflow definition.

One node pair per definition step (``wf_<step-id>`` generate +
``wf_<step-id>_tools``), reusing the same agent generate/tools split
as the ad-hoc graph (``app/agents/base.py``), so a workflow step's
approval interrupt never re-runs its LLM call either.

Execution model:

- The definition's steps run in dependency order (``ready_steps``):
  sequential mode is a single chain; parallel mode fans out — the
  router returns a LIST of ready step nodes and LangGraph runs them
  concurrently; conditional mode evaluates each step's ``condition``
  against previous steps' outputs (false → the step is SKIPPED, and
  the skip cascades to its dependents).
- Each step node runs its agent with a derived single-step plan
  (``plan=[the step], plan_index=0``) and merges the agent's step
  record, notes, and token delta back into the workflow state. The
  step's structured output lands in ``workflow_runtime[step_id]`` and
  is what later steps' ``{{step-<id>.output}}`` templates resolve
  against.
- Approval gate: a step with ``requires_approval`` (or a definition
  with ``requires_approval``) interrupts BEFORE it runs. Financial /
  delete steps (``approval_kind`` financial/delete, or
  ``requires_two_approvals``) interrupt with ``required_approvals: 2``;
  the runner waits for TWO distinct approvers (see
  ``app/graph/runner.py: resume_approval``).
- Step failure retries the step up to ``max_retries`` times (the
  router re-dispatches a ``retrying`` step); the failed attempt's
  StepRecord stays in the history. After the last retry the step —
  and the workflow — fail with the step's error details. Side effects
  are not duplicated across retries: tool calls are idempotent
  (``app/tools/executor.py``).
- Limits are enforced between steps: ``max_iterations`` /
  ``max_execution_seconds`` (definition limits) and per-step
  ``timeout_seconds`` fail the step (and the workflow) instead of
  hanging. Cancellation is honoured at step entry (and by the runner
  cancelling the running task — see ``runner.cancel``).
"""

from __future__ import annotations

from datetime import datetime, timezone

from langgraph.graph import END, START, StateGraph
from langgraph.types import interrupt

from app.agents.base import _approval_granted, run_agent_tools
from app.graph.builder import _NODE_MODULES
from app.graph.state import GraphState, PlanStep, StepRecord, normalize_state
from app.graph.workflow import (
    WorkflowDefinitionError,
    WorkflowDefinitionModel,
    WorkflowStepDef,
    evaluate_condition,
    ready_steps,
    resolve_templates,
    validate_workflow_definition,
    workflow_failed_step,
    workflow_is_complete,
)
from app.llm.provider import LLMProvider
from app.tools.executor import ToolExecutor


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _elapsed_seconds(started_at: str | None) -> float | None:
    if not started_at:
        return None
    try:
        start = datetime.fromisoformat(started_at)
    except ValueError:
        return None
    return (datetime.now(timezone.utc) - start).total_seconds()


def _runtime_entry(state: GraphState, step_id: str) -> dict:
    return dict((state.workflow_runtime or {}).get(step_id) or {})


def _with_runtime(state: GraphState, step_id: str, entry: dict) -> dict:
    """Partial runtime update (one step's entry only).

    The state's ``workflow_runtime`` reducer merges per step id, so
    parallel branches never overwrite each other's entries.
    """
    return {"workflow_runtime": {step_id: dict(entry)}}


def _skipped_record(step_id: str, agent_type: str, reason: str) -> StepRecord:
    return StepRecord(
        step_id=f"{agent_type}-{step_id}-skipped",
        agent_type=agent_type,
        step_type="System",
        status="skipped",
        summary=reason,
        output={"skipped": True, "reason": reason},
    )


def _fail_update(
    state: GraphState,
    step_id: str,
    entry: dict,
    error_code: str,
    error_message: str,
    agent_type: str,
) -> dict:
    """Terminal failure of one step (and therefore the workflow)."""
    entry = dict(entry)
    entry["status"] = "failed"
    entry["error"] = {"code": error_code, "message": error_message}
    record = StepRecord(
        step_id=f"{agent_type}-{step_id}-failed",
        agent_type=agent_type,
        step_type="System",
        status="failed",
        summary=error_message,
        error_code=error_code,
        error_message=error_message,
        # The retry rewind needs to know which workflow step (and
        # which node) produced this failure.
        output={"workflow_step_id": step_id},
    )
    update = _with_runtime(state, step_id, entry)
    update["steps"] = [record]
    update["status"] = "failed"
    update["error_code"] = error_code
    update["error_message"] = error_message
    return update


def _step_outputs(state: GraphState) -> dict[str, dict]:
    """Completed steps' structured outputs (template source)."""
    outputs: dict[str, dict] = {}
    for step_id, entry in (state.workflow_runtime or {}).items():
        if entry.get("status") == "completed" and isinstance(entry.get("output"), dict):
            outputs[step_id] = dict(entry["output"])
    return outputs


def _derived_state(
    state: GraphState,
    step: WorkflowStepDef,
    resolved_input: dict,
    pending_tool_call: dict | None = None,
) -> GraphState:
    """Single-step view of the workflow state for the agent nodes."""
    return GraphState(
        execution_id=state.execution_id,
        organization_id=state.organization_id,
        user_id=state.user_id,
        language=state.language,
        task=step.name or step.id,
        input=dict(resolved_input),
        plan=[PlanStep(agent_type=step.agent_type, description=step.name or step.id)],
        plan_index=0,
        agent_configs=dict(state.agent_configs),
        approved_approvals=list(state.approved_approvals),
        iterations=state.iterations,
        max_iterations=state.max_iterations,
        max_execution_seconds=state.max_execution_seconds,
        pending_tool_call=pending_tool_call,
        regenerate_note=None,
    )


def _merge_agent_update(
    state: GraphState, step_id: str, entry: dict, agent_update: dict
) -> dict:
    """Merge a generate/tools node update back into workflow state.

    Only the keys the workflow owns are carried over: step records,
    notes, token deltas, iterations, current agent, and the merged
    approved-approval list. ``plan_index`` / ``pending_tool_call`` /
    ``regenerate_note`` belong to the derived single-step plan and are
    handled explicitly by the caller, never copied wholesale.
    """
    update: dict = {}
    if agent_update.get("steps"):
        update["steps"] = list(agent_update["steps"])
    if agent_update.get("notes"):
        update["notes"] = list(agent_update["notes"])
    if agent_update.get("token_usage") is not None:
        update["token_usage"] = agent_update["token_usage"]
    if agent_update.get("iterations") is not None:
        # Delta (1 per completed agent step) — the add reducer sums
        # parallel branches instead of racing on an absolute value.
        update["iterations"] = agent_update["iterations"]
    if agent_update.get("approved_approvals") is not None:
        update["approved_approvals"] = list(agent_update["approved_approvals"])
    if agent_update.get("tool_calls") is not None:
        update["tool_calls"] = list(agent_update["tool_calls"])
    update.update(_with_runtime(state, step_id, entry))
    return update


def _handle_agent_failure(
    state: GraphState,
    step,
    entry: dict,
    agent_update: dict,
) -> dict:
    """A failed agent call: retry the step, or fail it (and the workflow).

    The failed attempt's StepRecord stays in the history; a ``retrying``
    step is re-dispatched by the router until ``max_retries`` is spent.
    """
    entry = dict(entry)
    attempt = int(entry.get("attempt", 0)) + 1
    entry["attempt"] = attempt
    failed_records = agent_update.get("steps") or []
    # Stamp the workflow step id on the failed record(s) so the retry
    # rewind can find the node that produced the failure.
    stamped = []
    for record in failed_records:
        output = dict(record.output or {})
        output["workflow_step_id"] = step.id
        stamped.append(record.model_copy(update={"output": output}))
    if stamped:
        agent_update = dict(agent_update)
        agent_update["steps"] = stamped
        failed_records = stamped
    error_code = "step_failed"
    error_message = "The step failed."
    if failed_records:
        last = failed_records[-1]
        error_code = last.error_code or error_code
        error_message = last.error_message or error_message
    entry["error"] = {"code": error_code, "message": error_message}
    entry["started_at"] = None  # per-attempt timeout restarts on retry
    update = _merge_agent_update(state, step.id, entry, agent_update)
    if attempt <= step.max_retries:
        entry["status"] = "retrying"
        update.update(_with_runtime(state, step.id, entry))
        return update
    entry["status"] = "failed"
    update.update(_with_runtime(state, step.id, entry))
    update["status"] = "failed"
    update["error_code"] = error_code
    update["error_message"] = error_message
    return update


def make_workflow_step_node(definition, step, provider, executor, retriever=None):
    """Generate node for one workflow step (``wf_<step-id>``)."""

    async def step_node(state: GraphState) -> dict:
        state = normalize_state(state)
        entry = _runtime_entry(state, step.id)
        if state.status in ("failed", "cancelled") or state.cancel_requested:
            return {"status": "cancelled"} if state.cancel_requested else {}
        # Limits (between-steps enforcement).
        if state.iterations >= state.max_iterations:
            return _fail_update(
                state, step.id, entry, "max_iterations_exceeded",
                f"Workflow exceeded maxIterations ({state.max_iterations}).",
                step.agent_type,
            )
        elapsed = _elapsed_seconds(state.workflow_started_at)
        if elapsed is not None and elapsed > state.max_execution_seconds:
            return _fail_update(
                state, step.id, entry, "max_time_exceeded",
                f"Workflow exceeded maxExecutionTimeSeconds ({state.max_execution_seconds}).",
                step.agent_type,
            )
        if entry.get("started_at"):
            step_elapsed = _elapsed_seconds(str(entry["started_at"]))
            if step_elapsed is not None and step_elapsed > step.timeout_seconds:
                return _fail_update(
                    state, step.id, entry, "step_timeout",
                    f"Step {step.id!r} exceeded timeoutSeconds ({step.timeout_seconds}).",
                    step.agent_type,
                )
        # A skipped dependency skips this step too (cascade).
        skipped_deps = [
            dep for dep in step.depends_on
            if (state.workflow_runtime.get(dep) or {}).get("status") == "skipped"
        ]
        if skipped_deps:
            entry["status"] = "skipped"
            entry["output"] = {}
            update = _with_runtime(state, step.id, entry)
            update["steps"] = [
                _skipped_record(
                    step.id, step.agent_type,
                    f"Skipped: dependency {skipped_deps[0]!r} was skipped.",
                )
            ]
            return update
        # Conditional routing: a false condition skips the step.
        if not evaluate_condition(step.condition, _step_outputs(state)):
            entry["status"] = "skipped"
            entry["output"] = {}
            update = _with_runtime(state, step.id, entry)
            update["steps"] = [
                _skipped_record(
                    step.id, step.agent_type,
                    f"Skipped: condition on step {step.condition.step!r} did not match.",
                )
            ]
            return update

        # Approval gate (before the step runs). Financial / delete
        # steps need TWO distinct approvers.
        needs_approval = bool(step.requires_approval or definition.requires_approval)
        required_approvals = (
            2
            if (step.requires_two_approvals or step.approval_kind in ("financial", "delete"))
            else 1
        )
        approval_key = f"wfstep:{step.id}"
        modification_note: str | None = entry.get("regenerate_note")
        if needs_approval and approval_key not in state.approved_approvals:
            decision = interrupt(
                {
                    "type": "approval_required",
                    "step_id": step.id,
                    "step_name": step.name,
                    "agent_type": step.agent_type,
                    "summary": f"Approval required before workflow step: {step.name or step.id}",
                    "approval_key": approval_key,
                    "required_approvals": required_approvals,
                    "approval_kind": step.approval_kind,
                }
            )
            if not _approval_granted(decision):
                return _fail_update(
                    state, step.id, entry, "approval_rejected",
                    "The approval for this workflow step was rejected.",
                    step.agent_type,
                )
            if isinstance(decision, dict) and decision.get("modification"):
                if int(entry.get("modifications", 0)) >= 1:
                    return _fail_update(
                        state, step.id, entry, "approval_rejected",
                        "A second modification was requested on the same step.",
                        step.agent_type,
                    )
                modification_note = str(decision["modification"])
                entry["modifications"] = int(entry.get("modifications", 0)) + 1

        # Resolve the step's input templates against the execution
        # input and completed steps' outputs.
        try:
            resolved_input = resolve_templates(
                step.input, state.input, _step_outputs(state)
            )
        except WorkflowDefinitionError as exc:
            return _fail_update(
                state, step.id, entry, "template_error", exc.message,
                step.agent_type,
            )
        if not isinstance(resolved_input, dict):
            resolved_input = {"value": resolved_input}

        if not entry.get("started_at"):
            entry["started_at"] = _now_iso()
        entry["status"] = "running"
        entry["resolved_input"] = dict(resolved_input)
        derived = _derived_state(state, step, resolved_input)
        if modification_note is not None:
            derived = derived.model_copy(update={"regenerate_note": modification_note})
        # The agent module's own node (Research answers knowledge
        # questions from retrieved chunks; Supervisor builds its plan;
        # Documentation builds the report). The derived state carries a
        # single-step plan, so the node runs exactly this step's agent.
        module = _NODE_MODULES[step.agent_type]
        if step.agent_type == "research":
            generate_fn = module.make_node(provider, executor, retriever)
        else:
            generate_fn = module.make_node(provider, executor)
        agent_update = await generate_fn(derived)
        # run_agent_node parks tool calls under the ad-hoc step key;
        # re-key them to this workflow step for idempotency.
        pending = agent_update.get("pending_tool_call")
        if isinstance(pending, dict):
            pending = dict(pending)
            pending["step_key"] = f"wf_{step.id}"
            agent_update = dict(agent_update)
            agent_update["pending_tool_call"] = pending
        entry.pop("regenerate_note", None)
        if agent_update.get("status") == "failed":
            return _handle_agent_failure(state, step, entry, agent_update)
        if pending is not None:
            # Tools parked: the tools node runs them next.
            entry["pending_tool_call"] = pending
            return _merge_agent_update(state, step.id, entry, agent_update)
        # Step completed in the generate node (no tools).
        records = agent_update.get("steps") or []
        entry["status"] = "completed"
        entry["pending_tool_call"] = None
        entry["output"] = _step_output(agent_update, records)
        update = _merge_agent_update(state, step.id, entry, agent_update)
        if needs_approval and approval_key not in state.approved_approvals:
            update["approved_approvals"] = list(
                dict.fromkeys([*state.approved_approvals, approval_key])
            )
        return update

    return step_node


def make_workflow_step_tools_node(definition, step, provider, executor):
    """Tools node for one workflow step (``wf_<step-id>_tools``)."""

    async def step_tools_node(state: GraphState) -> dict:
        state = normalize_state(state)
        entry = _runtime_entry(state, step.id)
        pending = entry.get("pending_tool_call")
        if not pending:
            return {}
        if state.status in ("failed", "cancelled") or state.cancel_requested:
            return {"status": "cancelled"} if state.cancel_requested else {}
        resolved_input = entry.get("resolved_input") or {}
        derived = _derived_state(
            state, step, resolved_input, pending_tool_call=dict(pending)
        )
        agent_update = await run_agent_tools(
            derived, step.agent_type, provider, executor
        )
        if agent_update.get("status") == "failed":
            return _handle_agent_failure(state, step, entry, agent_update)
        if agent_update.get("regenerate_note") is not None:
            # Modification: back to the generate node with the note.
            entry["regenerate_note"] = str(agent_update["regenerate_note"])
            entry["pending_tool_call"] = None
            return _merge_agent_update(state, step.id, entry, agent_update)
        records = agent_update.get("steps") or []
        entry["status"] = "completed"
        entry["pending_tool_call"] = None
        entry["output"] = _step_output(agent_update, records)
        return _merge_agent_update(state, step.id, entry, agent_update)

    return step_tools_node


def _step_output(agent_update: dict, records: list) -> dict:
    """Structured output of a finished step.

    Documentation's node puts the report on the update itself
    (``update["output"]``); every other agent's output is its step
    record's output.
    """
    output = agent_update.get("output")
    if isinstance(output, dict) and output:
        return dict(output)
    if records:
        return dict(records[0].output or {})
    return {}


def build_workflow_graph(
    definition: dict | WorkflowDefinitionModel,
    provider: LLMProvider,
    executor: ToolExecutor,
    checkpointer: object | None = None,
    retriever: object | None = None,
):
    """Build + compile the graph for one workflow definition.

    ``retriever`` is accepted for signature parity with
    ``build_graph``; workflow steps run their agents the same way the
    ad-hoc graph does (the Research agent's grounded path applies when
    the execution input carries a knowledge question).
    """
    validated = (
        definition
        if isinstance(definition, WorkflowDefinitionModel)
        else validate_workflow_definition(definition)
    )
    graph = StateGraph(GraphState)
    destinations: dict[str, str] = {END: END}
    for step in validated.steps:
        graph.add_node(
            f"wf_{step.id}",
            make_workflow_step_node(validated, step, provider, executor, retriever),
        )
        graph.add_node(
            f"wf_{step.id}_tools",
            make_workflow_step_tools_node(validated, step, provider, executor),
        )
        destinations[f"wf_{step.id}"] = f"wf_{step.id}"
        destinations[f"wf_{step.id}_tools"] = f"wf_{step.id}_tools"

    def route_workflow(state: GraphState):
        state = normalize_state(state)
        if state.status in ("failed", "cancelled"):
            return END
        runtime = state.workflow_runtime or {}
        if workflow_failed_step(validated, runtime) is not None:
            return END
        if workflow_is_complete(validated, runtime):
            return END
        ready = ready_steps(validated, runtime)
        retrying = [
            s.id for s in validated.steps
            if (runtime.get(s.id) or {}).get("status") == "retrying"
        ]
        targets = [f"wf_{step_id}" for step_id in ready]
        targets += [f"wf_{step_id}" for step_id in retrying if f"wf_{step_id}" not in targets]
        if not targets:
            # No step is ready and the workflow is not complete: a
            # parallel branch is still running (its router will run
            # when it finishes), or the definition deadlocked. END
            # ends this path only; the run truly ends when the last
            # router call finds the workflow complete/failed — and
            # the runner fails an incomplete workflow (see _handle_result).
            return END
        return targets[0] if len(targets) == 1 else targets

    def route_after_step(step):
        def route(state: GraphState):
            state = normalize_state(state)
            if state.status in ("failed", "cancelled"):
                return END
            entry = _runtime_entry(state, step.id)
            if entry.get("pending_tool_call") is not None:
                return f"wf_{step.id}_tools"
            if entry.get("regenerate_note") is not None:
                return f"wf_{step.id}"
            return route_workflow(state)

        return route

    def route_after_step_tools(step):
        def route(state: GraphState):
            state = normalize_state(state)
            if state.status in ("failed", "cancelled"):
                return END
            entry = _runtime_entry(state, step.id)
            if entry.get("regenerate_note") is not None:
                return f"wf_{step.id}"
            return route_workflow(state)

        return route

    graph.add_conditional_edges(START, route_workflow, destinations)
    for step in validated.steps:
        graph.add_conditional_edges(
            f"wf_{step.id}", route_after_step(step), destinations
        )
        graph.add_conditional_edges(
            f"wf_{step.id}_tools", route_after_step_tools(step), destinations
        )
    return graph.compile(checkpointer=checkpointer)
