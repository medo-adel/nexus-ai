"""Tool executor — permission check + guards + call recording.

This is the server-side control the locked decisions require: an agent
may ONLY call tools in its declared set, with the call counts and
approval gates enforced here. Prompt wording is not a control — the
executor re-checks everything before any tool runs:

1. Tool exists (registry).
2. Tool is in the agent's allowed set (from AgentConfig / registry
   defaults — never from the LLM's claim).
3. Per-execution call limit for that tool (when configured).
4. Email: requires an ``approval_id`` that is in the execution's
   approved-approval set (issued by the .NET API). No approval → the
   call is refused with ``approval_required`` and NO email is sent.
5. Database: allow-list validation (see ``app/tools/database.py``).
6. Every call is recorded (tool, arguments with secrets redacted,
   duration, outcome) so executions are inspectable and auditable.
"""

from __future__ import annotations

import hashlib
import json
import time

from pydantic import BaseModel, Field

from app.config import Settings
from app.security.injection import redact_secrets
from app.security.validation import (
    OutputValidationError,
    ToolCallRequest,
    validate_tool_call,
)
from app.tools import database as db_tool
from app.tools import email as email_tool
from app.tools import web_search as search_tool
from app.tools.registry import TOOL_CATALOG, allowed_tools_for_agent, get_tool


class ToolRefusedError(ValueError):
    """Raised when a tool call is refused by a guard (not a tool failure)."""


class ToolUnavailableError(RuntimeError):
    """Raised when a tool's backend cannot run (provider down / unconfigured)."""


class ToolCallRecord(BaseModel):
    """One recorded tool call (auditable, secrets redacted)."""

    tool: str
    agent_type: str
    arguments: dict = Field(default_factory=dict)
    status: str  # "ok" | "refused" | "failed" | "unavailable"
    duration_ms: int = 0
    result_summary: str = ""
    error: str | None = None
    # Phase 6: True when this record is a replay of a recorded outcome
    # (the side effect was NOT executed again).
    idempotent_replay: bool = False


class ToolExecutor:
    """Executes validated tool calls under server-side guards."""

    def __init__(
        self,
        *,
        organization_id: str,
        execution_id: str,
        agent_allowed_tools: dict[str, set[str]] | None = None,
        approved_approvals: set[str] | None = None,
        max_calls_per_execution: dict[str, int] | None = None,
        settings: Settings | None = None,
        web_search_provider: search_tool.WebSearchProvider | None = None,
        database_backend: db_tool.DatabaseBackend | None = None,
        smtp_client_factory: object | None = None,
        idempotency_store: dict | None = None,
    ) -> None:
        self.organization_id = organization_id
        self.execution_id = execution_id
        self._agent_allowed_tools = agent_allowed_tools or {}
        self._approved_approvals = set(approved_approvals or set())
        self._max_calls = max_calls_per_execution or {}
        self._settings = settings
        self._web_search_provider = web_search_provider or search_tool.DuckDuckGoProvider(settings)
        self._database_backend = database_backend
        self._smtp_client_factory = smtp_client_factory  # type: ignore[assignment]
        self._call_counts: dict[str, int] = {}
        self.calls: list[ToolCallRecord] = []
        # Phase 6 (risk 6): recorded outcomes of side-effecting calls,
        # keyed f"{execution_id}:{step_key}:{tool}:{args-hash}". The
        # runner seeds this from the checkpoint's ``side_effect_outcomes``
        # on retry and persists it back after a run, so a retried step
        # replays the recorded outcome instead of re-executing the side
        # effect (an email is sent exactly once across a retry). The
        # store is a plain dict owned by the runner (shared, never
        # copied per call) so concurrent parallel steps see each other.
        self.idempotency_store: dict = (
            idempotency_store if idempotency_store is not None else {}
        )

    def idempotency_key(
        self, tool_code: str, arguments: dict, step_key: str
    ) -> str | None:
        """Idempotency key for a call, or None when the tool has no side effects.

        Only tools that require approval (email in v1) get a key: read-only
        tools are safe to re-run. The approval id is excluded from the
        key — the same send re-approved under a new approval id is still
        the same send. The step key scopes the key so two different steps
        sending the same email are two distinct sends.
        """
        definition = TOOL_CATALOG.get(tool_code)
        if definition is None or not definition.requires_approval:
            return None
        args = {k: v for k, v in (arguments or {}).items() if k != "approval_id"}
        digest = hashlib.sha256(
            json.dumps(args, sort_keys=True, default=str).encode("utf-8")
        ).hexdigest()[:16]
        return f"{self.execution_id}:{step_key}:{tool_code}:{digest}"

    # -- guards ---------------------------------------------------------
    def allowed_tools(self, agent_type: str) -> set[str]:
        """Server-side allowed set for ``agent_type`` (config beats default)."""
        if agent_type in self._agent_allowed_tools:
            return set(self._agent_allowed_tools[agent_type])
        return set(allowed_tools_for_agent(agent_type))

    def _check_permission(self, agent_type: str, tool_code: str) -> None:
        if get_tool(tool_code) is None:
            raise ToolRefusedError(f"Unknown tool: {tool_code!r}.")
        if tool_code not in self.allowed_tools(agent_type):
            raise ToolRefusedError(
                f"Agent {agent_type!r} may not call tool {tool_code!r}. "
                "The tool is outside its declared set."
            )
        limit = self._max_calls.get(tool_code)
        used = self._call_counts.get(tool_code, 0)
        if limit is not None and used >= limit:
            raise ToolRefusedError(
                f"Tool {tool_code!r} call limit ({limit} per execution) reached."
            )

    # -- execution ------------------------------------------------------
    def peek_replay(
        self, agent_type: str, call: ToolCallRequest, step_key: str = ""
    ) -> str | None:
        """Recorded outcome for this exact call, or None.

        Validation + permission guards apply; approval is NOT required
        to replay an effect that already ran under an approval. Used by
        the tools node so a retried step replays the outcome WITHOUT
        interrupting for a second approval for the same send.
        """
        try:
            validated = validate_tool_call(call)
            self._check_permission(agent_type, validated.tool)
        except (ToolRefusedError, OutputValidationError):
            return None
        key = self.idempotency_key(
            validated.tool, validated.arguments, step_key or "default"
        )
        if key is None:
            return None
        recorded = self.idempotency_store.get(key)
        return str(recorded.get("result_summary", "")) if recorded else None

    async def execute(
        self, agent_type: str, call: ToolCallRequest, idempotency_step_key: str = ""
    ) -> ToolCallRecord:
        """Validate, guard, run, and record one tool call.

        ``idempotency_step_key`` scopes the idempotency key to the
        calling step (ad-hoc: ``f"plan:{plan_index}"``; workflow:
        ``f"wf:{step_id}"``). A side-effecting call whose key is already
        recorded replays the recorded outcome and never re-runs.
        """
        started = time.monotonic()
        safe_args = self._redacted_args(call.arguments)
        # Phase 6 idempotency replay: checked AFTER validation + guards
        # (a refused call is never recorded, so it is never replayed)
        # but BEFORE the approval check — an effect that already ran
        # under an approval replays without a second approval interrupt.
        replay_key: str | None = None
        try:
            validated = validate_tool_call(call)
            self._check_permission(agent_type, validated.tool)
            replay_key = self.idempotency_key(
                validated.tool,
                validated.arguments,
                idempotency_step_key or "default",
            )
            if replay_key is not None and replay_key in self.idempotency_store:
                recorded = self.idempotency_store[replay_key]
                record = ToolCallRecord(
                    tool=call.tool,
                    agent_type=agent_type,
                    arguments=safe_args,
                    status="ok",
                    duration_ms=int((time.monotonic() - started) * 1000),
                    result_summary=str(recorded.get("result_summary", "")),
                    idempotent_replay=True,
                )
                self.calls.append(record)
                return record
            definition = TOOL_CATALOG[validated.tool]
            if definition.requires_approval:
                self._check_approval(validated)
            result_summary = await self._run(validated)
            status = "ok"
            error = None
        except (ToolRefusedError, OutputValidationError) as exc:
            status, error, result_summary = "refused", str(exc), ""
        except (
            email_tool.EmailUnavailableError,
            db_tool.DatabaseUnavailableError,
            ToolUnavailableError,
        ) as exc:
            status, error, result_summary = "unavailable", str(exc), ""
        except Exception as exc:  # noqa: BLE001 — a tool failure must not crash the graph.
            status, error, result_summary = "failed", f"{type(exc).__name__}: {exc}", ""
        duration_ms = int((time.monotonic() - started) * 1000)
        record = ToolCallRecord(
            tool=call.tool,
            agent_type=agent_type,
            arguments=safe_args,
            status=status,
            duration_ms=duration_ms,
            result_summary=result_summary,
            error=error,
        )
        self.calls.append(record)
        if status == "ok":
            self._call_counts[call.tool] = self._call_counts.get(call.tool, 0) + 1
            if replay_key is not None:
                # Record the outcome so a retry replays it.
                self.idempotency_store[replay_key] = {"result_summary": result_summary}
        return record

    def _check_approval(self, call: ToolCallRequest) -> None:
        """Email gate: the call must carry an approved approval id."""
        approval_id = str(call.arguments.get("approval_id", "") or "")
        if not approval_id:
            raise ToolRefusedError(
                "Email sending requires a human approval: no approval_id was provided."
            )
        if approval_id not in self._approved_approvals:
            raise ToolRefusedError(
                "Email sending requires a human approval: approval "
                f"{approval_id!r} is not in this execution's approved set. "
                "No email was sent."
            )

    async def _run(self, call: ToolCallRequest) -> str:
        if call.tool == "web_search":
            query = str(call.arguments.get("query", ""))
            max_results = int(call.arguments.get("max_results", 5) or 5)
            result = await self._web_search_provider.search(
                query, max(1, min(10, max_results))
            )
            if not result.available:
                raise ToolUnavailableError(result.error or "Web search unavailable.")
            return f"{len(result.results)} result(s) for {query!r}."
        if call.tool == "email":
            if self._settings is None:
                raise email_tool.EmailUnavailableError("Email is not configured.")
            request = email_tool.validate_email_request(dict(call.arguments))
            sent = email_tool.send_email(
                request, self._settings, self._smtp_client_factory
            )
            return f"Email sent to {', '.join(sent.recipients)}."
        if call.tool == "database_readonly":
            request = db_tool.validate_database_request(dict(call.arguments))
            if self._database_backend is None:
                raise db_tool.DatabaseUnavailableError(
                    "Database tool is not configured (no backend)."
                )
            sql, params = db_tool.build_query(request)
            rows = self._database_backend.execute(request.template, sql, params)
            return f"{len(rows)} row(s) from template {request.template!r}."
        raise ToolRefusedError(f"No executor for tool: {call.tool!r}.")

    @staticmethod
    def _redacted_args(arguments: dict) -> dict:
        return {k: redact_secrets(str(v)) for k, v in arguments.items()}
