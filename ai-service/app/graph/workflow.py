"""Workflow definitions — reusable, durable workflows (Phase 6).

A workflow definition is the template: ordered steps, an agent per
step, dependencies, routing mode, inputs/outputs, timeouts, retry
policies, and limits. It is defined once (by the .NET API, stored as
``WorkflowDefinition.definition_json``) and executed many times — each
execution builds a LangGraph from it (see ``workflow_builder.py``).

Definition shape (mirrors API contracts §8.1):

- ``mode``: ``sequential`` | ``parallel`` | ``conditional``.
- ``steps[]``: ``id``, ``name``, ``agentType`` (one of the 9 agents),
  ``agentId`` (the .NET agent row; informational here — the graph
  routes by agent type), ``dependsOn`` (step ids), ``input`` (template
  values), ``requiresApproval``, ``requiresTwoApprovals`` (Phase 6
  extension: financial / delete steps need TWO distinct approvers),
  ``approvalKind`` (``standard`` | ``financial`` | ``delete``),
  ``timeoutSeconds``, ``maxRetries``, ``condition`` (conditional mode:
  run this step only when a previous step's output matches).
- ``limits``: ``maxExecutionTimeSeconds``, ``maxIterations``.
- ``onApprovalExpired``: ``Cancel`` | ``Pause`` (never auto-approve).

Templates (contracts §8.1): ``{{input.<field>}}`` refers to the
execution input; ``{{step-<id>.output}}`` refers to a previous step's
structured output (``{{step-1.output.findings}}`` drills into a
field). No other template source exists; an unresolvable reference
fails the step with ``template_error`` instead of inventing a value.

Validation here is pure (no DB, no LLM): unknown agent type,
duplicate step id, unknown dependency, dependency cycle, and
mode/dependsOn mismatch all raise :class:`WorkflowDefinitionError`
with a stable ``code`` (the .NET side maps these to 422). Agent
existence / active status is checked by the .NET API against its own
agent rows — this module only knows the 9 agent type names.
"""

from __future__ import annotations

import re
from collections import deque
from typing import Any

from pydantic import BaseModel, ConfigDict, Field

from app.graph.routing import AGENT_NODES

# Agent types a workflow step may name. Supervisor is allowed as a
# step (it re-plans within the step); the finish roles reviewer /
# documentation are steps like any other — the workflow, not the
# ad-hoc finish sequence, decides when the run ends.
WORKFLOW_AGENT_TYPES = frozenset(AGENT_NODES)

_TEMPLATE_RE = re.compile(r"\{\{\s*([^{}]+?)\s*\}\}")


class WorkflowDefinitionError(ValueError):
    """A workflow definition (or a template in it) is invalid."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code
        self.message = message


class WorkflowStepCondition(BaseModel):
    """Run this step only when a previous step's output matches.

    ``step`` is the step id, ``field`` a dotted path into that step's
    structured output (``""`` means the whole output), ``equals`` the
    value it must equal. A step whose condition is false is SKIPPED
    (recorded, never run); its dependents are skipped too.
    """

    step: str
    field: str = ""
    equals: Any = None


class WorkflowStepDef(BaseModel):
    """One step of a workflow definition (API contracts §8.1).

    Field names are snake_case; the camelCase aliases are the contract
    shape the .NET API sends (``agentType``, ``dependsOn``, ...).
    ``populate_by_name`` accepts BOTH, so a definition validated here
    and a definition serialised by .NET agree.
    """

    model_config = ConfigDict(populate_by_name=True)

    id: str
    name: str = ""
    agent_type: str = Field(alias="agentType")
    agent_id: str | None = Field(default=None, alias="agentId")
    depends_on: list[str] = Field(default_factory=list, alias="dependsOn")
    input: dict = Field(default_factory=dict)
    requires_approval: bool = Field(default=False, alias="requiresApproval")
    requires_two_approvals: bool = Field(default=False, alias="requiresTwoApprovals")
    approval_kind: str = Field(default="standard", alias="approvalKind")
    timeout_seconds: int = Field(default=300, alias="timeoutSeconds")
    max_retries: int = Field(default=2, alias="maxRetries")
    condition: WorkflowStepCondition | None = None


class WorkflowLimits(BaseModel):
    """Hard caps for any execution of the definition."""

    model_config = ConfigDict(populate_by_name=True)

    max_execution_seconds: int = Field(default=3600, alias="maxExecutionTimeSeconds")
    max_iterations: int = Field(default=50, alias="maxIterations")


class WorkflowDefinitionModel(BaseModel):
    """A validated workflow definition."""

    model_config = ConfigDict(populate_by_name=True)

    name: str = ""
    mode: str = "sequential"  # sequential | parallel | conditional
    steps: list[WorkflowStepDef] = Field(default_factory=list)
    limits: WorkflowLimits = Field(default_factory=WorkflowLimits)
    on_approval_expired: str = Field(default="Cancel", alias="onApprovalExpired")  # Cancel | Pause
    requires_approval: bool = Field(default=False, alias="requiresApproval")

    def step_by_id(self, step_id: str) -> WorkflowStepDef | None:
        for step in self.steps:
            if step.id == step_id:
                return step
        return None


def validate_workflow_definition(raw: dict | None) -> WorkflowDefinitionModel:
    """Validate a raw definition dict; raises WorkflowDefinitionError.

    Checks (in order): shape, mode, at least one step, known agent
    types, duplicate step ids, unknown dependencies, dependency
    cycles, sequential-mode single chain, condition references, and
    limits / timeouts / retries in range.
    """
    if not isinstance(raw, dict):
        raise WorkflowDefinitionError(
            "invalid_definition", "Workflow definition must be an object."
        )
    try:
        definition = WorkflowDefinitionModel.model_validate(raw)
    except Exception as exc:  # noqa: BLE001 — Pydantic shape errors become a stable code.
        raise WorkflowDefinitionError(
            "invalid_definition",
            f"Workflow definition failed validation: {exc}",
        ) from exc

    if definition.mode not in ("sequential", "parallel", "conditional"):
        raise WorkflowDefinitionError(
            "invalid_mode", f"Unknown workflow mode: {definition.mode!r}."
        )
    if not definition.steps:
        raise WorkflowDefinitionError("empty_workflow", "A workflow needs at least one step.")
    if definition.on_approval_expired not in ("Cancel", "Pause"):
        raise WorkflowDefinitionError(
            "invalid_on_approval_expired",
            f"on_approval_expired must be Cancel or Pause, got {definition.on_approval_expired!r}.",
        )
    if definition.limits.max_execution_seconds <= 0:
        raise WorkflowDefinitionError(
            "invalid_limits", "limits.maxExecutionTimeSeconds must be > 0."
        )
    if definition.limits.max_iterations <= 0:
        raise WorkflowDefinitionError(
            "invalid_limits", "limits.maxIterations must be > 0."
        )

    seen: set[str] = set()
    for step in definition.steps:
        if not step.id:
            raise WorkflowDefinitionError("invalid_step", "Every step needs a non-empty id.")
        if step.id in seen:
            raise WorkflowDefinitionError(
                "duplicate_step_id", f"Duplicate step id: {step.id!r}."
            )
        seen.add(step.id)
        if step.agent_type not in WORKFLOW_AGENT_TYPES:
            raise WorkflowDefinitionError(
                "unknown_agent",
                f"Step {step.id!r} names unknown agent type {step.agent_type!r}.",
            )
        if step.timeout_seconds <= 0:
            raise WorkflowDefinitionError(
                "invalid_step", f"Step {step.id!r}: timeoutSeconds must be > 0."
            )
        if step.max_retries < 0:
            raise WorkflowDefinitionError(
                "invalid_step", f"Step {step.id!r}: maxRetries must be >= 0."
            )
        if step.approval_kind not in ("standard", "financial", "delete"):
            raise WorkflowDefinitionError(
                "invalid_step",
                f"Step {step.id!r}: approvalKind must be standard, financial or delete.",
            )
        if step.requires_two_approvals and step.approval_kind == "standard":
            # Two approvers without a financial/delete kind is a
            # contradiction in terms — the kind is what justifies it.
            raise WorkflowDefinitionError(
                "invalid_step",
                f"Step {step.id!r}: requiresTwoApprovals needs approvalKind "
                "financial or delete.",
            )
        for dep in step.depends_on:
            if dep == step.id:
                raise WorkflowDefinitionError(
                    "dependency_cycle", f"Step {step.id!r} depends on itself."
                )
            if dep not in seen and all(s.id != dep for s in definition.steps):
                raise WorkflowDefinitionError(
                    "unknown_dependency",
                    f"Step {step.id!r} depends on unknown step {dep!r}.",
                )
        if step.condition is not None and step.condition.step not in seen:
            if all(s.id != step.condition.step for s in definition.steps):
                raise WorkflowDefinitionError(
                    "unknown_dependency",
                    f"Step {step.id!r}: condition refers to unknown step "
                    f"{step.condition.step!r}.",
                )

    _check_no_cycle(definition)
    if definition.mode == "sequential":
        _check_single_chain(definition)
    return definition


def _check_no_cycle(definition: WorkflowDefinitionModel) -> None:
    """Kahn's algorithm: every step must be reachable in dependency order."""
    order = topological_order(definition)
    if len(order) != len(definition.steps):
        raise WorkflowDefinitionError(
            "dependency_cycle",
            "The workflow's dependsOn graph contains a cycle.",
        )


def _check_single_chain(definition: WorkflowDefinitionModel) -> None:
    """Sequential mode: dependsOn must form one linear chain (§8.1)."""
    order = topological_order(definition)
    by_id = {s.id: s for s in definition.steps}
    for position, step_id in enumerate(order):
        step = by_id[step_id]
        if position == 0:
            if step.depends_on:
                raise WorkflowDefinitionError(
                    "mode_mismatch",
                    "Sequential mode: the first step must not depend on any step.",
                )
        else:
            if step.depends_on != [order[position - 1]]:
                raise WorkflowDefinitionError(
                    "mode_mismatch",
                    f"Sequential mode: step {step.id!r} must depend only on "
                    f"{order[position - 1]!r} (single chain).",
                )


def topological_order(definition: WorkflowDefinitionModel) -> list[str]:
    """Step ids in dependency order (Kahn; empty tail on cycle)."""
    in_degree: dict[str, int] = {s.id: 0 for s in definition.steps}
    dependents: dict[str, list[str]] = {s.id: [] for s in definition.steps}
    for step in definition.steps:
        for dep in step.depends_on:
            if dep in in_degree:
                in_degree[step.id] += 1
                dependents[dep].append(step.id)
    queue: deque[str] = deque(
        s.id for s in definition.steps if in_degree[s.id] == 0
    )
    order: list[str] = []
    while queue:
        current = queue.popleft()
        order.append(current)
        for child in dependents[current]:
            in_degree[child] -= 1
            if in_degree[child] == 0:
                queue.append(child)
    return order


def resolve_templates(
    value: Any, execution_input: dict, step_outputs: dict[str, dict]
) -> Any:
    """Resolve ``{{input.*}}`` / ``{{step-<id>.output...}}`` templates.

    Strings that are EXACTLY one template resolve to the referenced
    value as-is (dicts stay dicts); templates embedded in a longer
    string resolve to their JSON/text rendering. An unresolvable
    reference raises :class:`WorkflowDefinitionError` (``template_error``)
    — the step fails instead of running on an invented value.
    """
    if isinstance(value, str):
        stripped = value.strip()
        match = _TEMPLATE_RE.fullmatch(stripped)
        if match:
            return _resolve_reference(match.group(1), execution_input, step_outputs)
        def _replace(match: re.Match[str]) -> str:
            resolved = _resolve_reference(
                match.group(1), execution_input, step_outputs
            )
            if isinstance(resolved, str):
                return resolved
            import json

            return json.dumps(resolved, ensure_ascii=False, default=str)

        return _TEMPLATE_RE.sub(_replace, value)
    if isinstance(value, dict):
        return {
            key: resolve_templates(item, execution_input, step_outputs)
            for key, item in value.items()
        }
    if isinstance(value, list):
        return [
            resolve_templates(item, execution_input, step_outputs) for item in value
        ]
    return value


def _resolve_reference(
    reference: str, execution_input: dict, step_outputs: dict[str, dict]
) -> Any:
    parts = [part.strip() for part in reference.split(".")]
    if not parts:
        raise WorkflowDefinitionError("template_error", "Empty template reference.")
    if parts[0] == "input":
        return _drill(execution_input, parts[1:], reference)
    if parts[0].startswith("step-") or parts[0] == "step":
        # {{step-<id>.output...}} — the step id is everything up to ".output".
        if len(parts) < 2 or parts[1] != "output":
            raise WorkflowDefinitionError(
                "template_error",
                f"Template {reference!r} must reference a step's output "
                "({{step-<id>.output}}).",
            )
        step_id = parts[0]
        if step_id not in step_outputs:
            raise WorkflowDefinitionError(
                "template_error",
                f"Template {reference!r} refers to step {step_id!r}, "
                "which has no output yet.",
            )
        return _drill(step_outputs[step_id], parts[2:], reference)
    raise WorkflowDefinitionError(
        "template_error",
        f"Unknown template source in {reference!r}: only {{{{input.*}}}} "
        "and {{{{step-<id>.output}}}} exist.",
    )


def _drill(current: Any, parts: list[str], reference: str) -> Any:
    for part in parts:
        if isinstance(current, dict) and part in current:
            current = current[part]
        elif isinstance(current, list) and part.isdigit() and int(part) < len(current):
            current = current[int(part)]
        else:
            raise WorkflowDefinitionError(
                "template_error",
                f"Template {reference!r}: field {part!r} does not exist.",
            )
    return current


def evaluate_condition(
    condition: WorkflowStepCondition | None, step_outputs: dict[str, dict]
) -> bool:
    """True when the step should run (no condition, or it matches)."""
    if condition is None:
        return True
    if condition.step not in step_outputs:
        return False
    target: Any = step_outputs[condition.step]
    if condition.field:
        try:
            target = _drill(target, condition.field.split("."), condition.field)
        except WorkflowDefinitionError:
            return False
    return target == condition.equals


def ready_steps(
    definition: WorkflowDefinitionModel,
    runtime: dict[str, dict],
) -> list[str]:
    """Step ids ready to run: deps completed or skipped, not yet started/terminal.

    A step whose dependency was SKIPPED becomes ready and is then
    skipped itself by its own node (the skip cascades — a step cannot
    run on a skipped step's missing output). A step whose dependency
    FAILED never becomes ready: the router returns no ready steps and
    the run fails with the dependency's error.
    """
    ready: list[str] = []
    for step_id in topological_order(definition):
        status = (runtime.get(step_id) or {}).get("status", "pending")
        if status != "pending":
            continue
        fallback = WorkflowStepDef(id=step_id, agent_type="research")
        deps = (definition.step_by_id(step_id) or fallback).depends_on
        if all((runtime.get(dep) or {}).get("status") in ("completed", "skipped") for dep in deps):
            ready.append(step_id)
    return ready


def workflow_is_complete(
    definition: WorkflowDefinitionModel, runtime: dict[str, dict]
) -> bool:
    """Every step is completed, failed, or skipped."""
    return all(
        (runtime.get(step.id) or {}).get("status")
        in ("completed", "failed", "skipped")
        for step in definition.steps
    )


def workflow_failed_step(
    definition: WorkflowDefinitionModel, runtime: dict[str, dict]
) -> dict | None:
    """The first failed step's runtime entry, if any."""
    for step in definition.steps:
        entry = runtime.get(step.id) or {}
        if entry.get("status") == "failed":
            return {"step_id": step.id, **entry}
    return None
