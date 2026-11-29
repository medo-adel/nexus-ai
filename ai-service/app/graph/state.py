"""LangGraph state — typed Pydantic state for the single 9-agent graph.

One coordinated, stateful graph (locked decision), not independent
chatbots. The state is the single source of truth for a run: the plan,
the step history, token usage, the pending approval, and the final
output. Checkpoints persist this state (see ``checkpoints.py``), so a
run can pause on an approval interrupt, resume after a restart, and be
inspected step by step.

Reducers (``Annotated[..., operator.add]``): ``steps``, ``notes``, and
``tool_calls`` append; ``token_usage`` accumulates. Everything else is
replaced by the node's return value.
"""

from __future__ import annotations

import operator
from typing import Annotated

from pydantic import BaseModel, Field


class PlanStep(BaseModel):
    """One step of the Supervisor's plan: an agent + what it must do."""

    agent_type: str
    description: str = ""
    requires_approval: bool = False


class StepRecord(BaseModel):
    """One recorded agent step (mirrors ExecutionStep on the .NET side)."""

    step_id: str
    agent_type: str
    step_type: str = "LlmCall"  # LlmCall | ToolCall | Routing | ApprovalInterrupt | System
    status: str = "completed"  # completed | failed | skipped
    summary: str = ""
    output: dict = Field(default_factory=dict)
    prompt_tokens: int = 0
    completion_tokens: int = 0
    error_code: str | None = None
    error_message: str | None = None
    injection_flags: list[str] = Field(default_factory=list)


class TokenUsage(BaseModel):
    """Accumulated token usage for the execution (0 when unreported)."""

    prompt_tokens: int = 0
    completion_tokens: int = 0

    @property
    def total_tokens(self) -> int:
        return self.prompt_tokens + self.completion_tokens

    def add(self, other: "TokenUsage") -> "TokenUsage":
        return TokenUsage(
            prompt_tokens=self.prompt_tokens + other.prompt_tokens,
            completion_tokens=self.completion_tokens + other.completion_tokens,
        )


def _merge_workflow_runtime(left: dict, right: dict) -> dict:
    """Merge per-step runtime entries (parallel branches write different steps).

    Updates are PARTIAL (``{step_id: entry}``); a shallow merge would
    lose a concurrent branch's entry, so entries merge per step id.
    """
    merged = dict(left or {})
    for step_id, entry in (right or {}).items():
        merged[step_id] = {**merged.get(step_id, {}), **(entry or {})}
    return merged


def _merge_approvals(left: list[str], right: list[str]) -> list[str]:
    """Union of approved-approval ids, order-preserving, de-duplicated."""
    return list(dict.fromkeys([*(left or []), *(right or [])]))


def _add_token_usage(left: TokenUsage | dict, right: TokenUsage | dict) -> TokenUsage:
    # The checkpointer round-trips values through plain dicts; coerce
    # both sides back to TokenUsage before adding.
    left_model = left if isinstance(left, TokenUsage) else TokenUsage.model_validate(left or {})
    right_model = right if isinstance(right, TokenUsage) else TokenUsage.model_validate(right or {})
    return left_model.add(right_model)


class AgentConfigSnapshot(BaseModel):
    """The agent's active config, fetched from .NET at run start.

    Behaviour comes from here — not hardcoded in the agent modules
    (folder-structure §2, agents/ note).
    """

    model: str = "qwen2.5-coder:7b"
    temperature: float = 0.2
    max_tokens_per_call: int = 4096
    token_budget_per_execution: int = 50000
    timeout_seconds: int = 300
    max_retries: int = 2
    system_instructions: str = ""
    allowed_tools: list[str] = Field(default_factory=list)


class GraphState(BaseModel):
    """State of one execution inside the graph."""

    execution_id: str
    organization_id: str
    user_id: str = ""
    language: str = "ar"
    task: str = ""
    input: dict = Field(default_factory=dict)

    plan: list[PlanStep] = Field(default_factory=list)
    plan_index: int = 0
    current_agent: str | None = None

    steps: Annotated[list[StepRecord], operator.add] = Field(default_factory=list)
    notes: Annotated[list[str], operator.add] = Field(default_factory=list)
    tool_calls: Annotated[list[dict], operator.add] = Field(default_factory=list)
    token_usage: Annotated[TokenUsage, _add_token_usage] = Field(default_factory=TokenUsage)

    status: str = "running"  # running | waiting_approval | completed | failed | cancelled
    error_code: str | None = None
    error_message: str | None = None
    output: dict = Field(default_factory=dict)

    # Add-reducer with DELTA updates (nodes return 1 per completed
    # agent step): parallel branches each add their own increment
    # instead of racing to write an absolute value.
    iterations: Annotated[int, operator.add] = 0
    max_iterations: int = 50
    max_execution_seconds: int = 3600

    agent_configs: dict[str, AgentConfigSnapshot] = Field(default_factory=dict)
    # Union reducer: parallel steps may each record an approval grant.
    approved_approvals: Annotated[list[str], _merge_approvals] = Field(default_factory=list)
    pending_approval: dict | None = None
    modification_requests: int = 0

    # --- Phase 6: agent generate/tools split (duplicate-LLM-call fix) ---
    # The generate node (LLM call + validation) stores a validated tool
    # call list here and returns WITHOUT running tools; the tools node
    # runs them. The approval interrupt for a tool lives in the tools
    # node, which makes no LLM call, so resuming after an approval
    # re-enters the tools node only — the LLM call is never repeated.
    # (Phase 4 ran the LLM call in the same node as the interrupt, so
    # the interrupted agent's LLM call ran twice: once before suspend,
    # once after resume.)
    pending_tool_call: dict | None = None
    # Set by the tools node when a reviewer asks for a modification:
    # the router sends the run back to the generate node, which uses
    # this note in the prompt and then clears it.
    regenerate_note: str | None = None

    # --- Phase 6: workflow definitions ---
    # The raw workflow definition dict (see app/graph/workflow.py) when
    # this execution runs a workflow; None for ad-hoc runs.
    workflow_definition: dict | None = None
    # Per-step runtime for workflow runs: step_id -> {"status", "output",
    # "error", "attempt", "pending_tool_call", "regenerate_note",
    # "started_at"}. Plain dicts so checkpoints stay serialisable.
    workflow_runtime: Annotated[dict, _merge_workflow_runtime] = Field(default_factory=dict)
    # Idempotency outcomes for side-effecting tool calls, keyed by
    # f"{execution_id}:{step_key}:{tool}:{args-hash}" (see
    # app/tools/executor.py). A retried step replays the recorded
    # outcome instead of re-executing the side effect (risk 6).
    side_effect_outcomes: dict[str, dict] = Field(default_factory=dict)
    # Two-approver interrupts: how many distinct approvals this run's
    # pending approval needs (1 default, 2 for financial/delete steps)
    # and the approver user ids already recorded by the runner.
    approval_required_approvals: int = 1
    approvals_received: list[str] = Field(default_factory=list)
    # Set when a workflow run started (ISO timestamp); used for the
    # max_execution_seconds guard, enforced between steps.
    workflow_started_at: str | None = None
    # Set by the runner when a cancellation is requested while the
    # graph is suspended (e.g. waiting on an approval); workflow step
    # nodes check it at entry and stop cleanly.
    cancel_requested: bool = False


def normalize_state(state: "GraphState") -> "GraphState":
    """Re-validate state so nested items are models, not plain dicts.

    LangGraph checkpoints serialise state; on restore, nested items
    (plan steps, step records, token usage, agent configs) can arrive
    as plain dicts even though the top-level state is a GraphState.
    Round-tripping through dump/validate rebuilds every nested model.
    Call at the top of every node and routing function.
    """
    return GraphState.model_validate(state.model_dump(mode="python"))
