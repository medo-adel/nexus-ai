"""Internal execution API — the .NET API's contract with the AI service.

This API is INTERNAL ONLY (port 8000, never exposed to browsers or
tenants). The .NET API calls it; the AI service never calls the .NET
API for execution control — commands arrive via RabbitMQ, and this REST
surface is the synchronous control plane (start/status/cancel/approval
resume) the .NET ``AiServiceClient`` uses.

Endpoints (see docs/handover/phase4.md for the full internal contract):

- ``POST /executions`` → 202, starts a run in the background.
- ``GET /executions/{execution_id}`` → run status, steps, token usage.
- ``POST /executions/{execution_id}/cancel`` → cancel a run.
- ``POST /executions/{execution_id}/resume-approval`` → apply a .NET
  approval decision to a waiting run.
- ``POST /executions/{execution_id}/retry`` → retry a failed run from
  its last checkpoint (Phase 6, ADR-012).
- ``POST /executions/{execution_id}/expire-approval`` → apply an
  approval-expiry outcome (Cancel | Pause, never auto-approve).

The LLM provider is injected via ``app.state.llm_provider_factory``
(default: the real Ollama provider) so tests can substitute a stub
without touching production code.
"""

from __future__ import annotations

import uuid

from fastapi import APIRouter, Depends, Request
from fastapi.responses import JSONResponse

from app.api.schemas import (
    ApprovalResumeRequest,
    ExecutionStartRequest,
    ExecutionStatusResponse,
    ExpireApprovalRequest,
    StepSummary,
)
from app.config import get_settings
from app.graph.runner import ExecutionRunner, StartRequest
from app.graph.state import AgentConfigSnapshot
from app.llm.ollama import OllamaProvider
from app.llm.provider import LLMProvider
from app.messaging.publisher import InMemoryEventPublisher

router = APIRouter(tags=["executions"])


def get_runner(request: Request) -> ExecutionRunner:
    """Runner from app state (built in the lifespan)."""
    runner = getattr(request.app.state, "runner", None)
    if runner is None:
        raise RuntimeError("Execution runner is not initialised.")
    return runner


def get_provider(request: Request) -> LLMProvider:
    """LLM provider for this app (tests override the factory)."""
    factory = getattr(request.app.state, "llm_provider_factory", None)
    if factory is not None:
        return factory()
    return OllamaProvider(get_settings())


def _to_response(record) -> ExecutionStatusResponse:  # type: ignore[no-untyped-def]
    state = record.state
    steps = []
    if state is not None:
        steps = [
            StepSummary(
                stepId=step.step_id,
                agentType=step.agent_type,
                status=step.status,
                summary=step.summary,
                errorCode=step.error_code,
                errorMessage=step.error_message,
                promptTokens=step.prompt_tokens,
                completionTokens=step.completion_tokens,
            )
            for step in state.steps
        ]
    return ExecutionStatusResponse(
        executionId=record.execution_id,
        organizationId=record.organization_id,
        status=record.status,
        currentAgent=state.current_agent if state else None,
        steps=steps,
        tokenUsage={
            "promptTokens": state.token_usage.prompt_tokens if state else 0,
            "completionTokens": state.token_usage.completion_tokens if state else 0,
            "totalTokens": state.token_usage.total_tokens if state else 0,
        },
        output=dict(state.output) if state is not None else {},
        error=record.error,
        pendingApproval=record.pending_approval,
    )


@router.post("/executions", status_code=202)
async def start_execution(
    body: ExecutionStartRequest,
    request: Request,
    runner: ExecutionRunner = Depends(get_runner),
) -> JSONResponse:
    """Start an execution (202 — async; the run happens in the background)."""
    execution_id = body.execution_id or str(uuid.uuid4())
    configs = {
        agent: AgentConfigSnapshot.model_validate(payload or {})
        for agent, payload in (body.agent_configs or {}).items()
    }
    start_request = StartRequest(
        execution_id=execution_id,
        organization_id=str(body.organization_id),
        user_id=str(body.user_id or ""),
        task=body.task,
        input=dict(body.input or {}),
        language=body.language or "ar",
        agent_configs=configs,
        approved_approvals=list(body.approved_approvals or []),
        max_iterations=body.max_iterations or 50,
        max_execution_seconds=body.max_execution_seconds or 3600,
        correlation_id=str(getattr(request.state, "correlation_id", "")),
        workflow_definition=body.workflow_definition,
    )
    # The runner was built at startup; the route swaps in the current
    # provider (real Ollama in production, stub in tests) before starting.
    runner.set_provider(get_provider(request))
    await runner.start(start_request)
    return JSONResponse(
        status_code=202,
        content={
            "executionId": execution_id,
            "organizationId": str(body.organization_id),
            "status": "queued",
        },
    )


@router.get("/executions/{execution_id}", response_model=ExecutionStatusResponse)
async def get_execution(
    execution_id: str, runner: ExecutionRunner = Depends(get_runner)
) -> ExecutionStatusResponse:
    """Get an execution's status, steps, and token usage."""
    record = await runner.get_or_rehydrate(execution_id)
    if record is None:
        return ExecutionStatusResponse(
            executionId=execution_id,
            organizationId="",
            status="not_found",
            error="Unknown execution.",
        )
    return _to_response(record)


@router.post("/executions/{execution_id}/cancel")
async def cancel_execution(
    execution_id: str, runner: ExecutionRunner = Depends(get_runner)
) -> JSONResponse:
    """Cancel a running execution."""
    ok = await runner.cancel(execution_id)
    if not ok:
        return JSONResponse(
            status_code=404,
            content={"error": {"code": "not_found", "message": "Unknown execution."}},
        )
    record = runner.get(execution_id)
    return JSONResponse(
        status_code=200,
        content=_to_response(record).model_dump() if record else {"status": "cancelled"},
    )


@router.post("/executions/{execution_id}/resume-approval")
async def resume_approval(
    execution_id: str,
    body: ApprovalResumeRequest,
    runner: ExecutionRunner = Depends(get_runner),
) -> JSONResponse:
    """Apply a .NET approval decision (approve / reject / request_modification)."""
    ok, message = await runner.resume_approval(
        execution_id,
        body.approval_id,
        body.decision,
        body.comment or "",
        approver_user_id=body.approver_user_id or "",
        approvals_received_count=body.approvals_received_count,
    )
    if not ok:
        return JSONResponse(
            status_code=409,
            content={"error": {"code": "conflict", "message": message}},
        )
    record = runner.get(execution_id)
    content = _to_response(record).model_dump() if record else {"status": "running"}
    content["message"] = message
    return JSONResponse(status_code=200, content=content)


@router.post("/executions/{execution_id}/retry")
async def retry_execution(
    execution_id: str, runner: ExecutionRunner = Depends(get_runner)
) -> JSONResponse:
    """Retry a failed execution from its last checkpoint (Phase 6, ADR-012).

    Rewinds to the checkpoint before the failed step; completed steps
    are not re-run and recorded side effects replay instead of
    re-executing. 202 when the retry starts, 409 when the execution is
    not failed (or is already running).
    """
    ok, message = await runner.retry_from_checkpoint(execution_id)
    if not ok:
        return JSONResponse(
            status_code=409,
            content={"error": {"code": "conflict", "message": message}},
        )
    record = runner.get(execution_id)
    content = _to_response(record).model_dump() if record else {"status": "running"}
    content["message"] = message
    return JSONResponse(status_code=202, content=content)


@router.post("/executions/{execution_id}/expire-approval")
async def expire_approval(
    execution_id: str,
    body: ExpireApprovalRequest,
    runner: ExecutionRunner = Depends(get_runner),
) -> JSONResponse:
    """Apply an approval-expiry outcome (Cancel | Pause, never auto-approve)."""
    if body.outcome not in ("Cancel", "Pause"):
        return JSONResponse(
            status_code=400,
            content={
                "error": {
                    "code": "validation_failed",
                    "message": "outcome must be Cancel or Pause.",
                }
            },
        )
    ok, message = await runner.expire_approval(execution_id, body.outcome)
    if not ok:
        return JSONResponse(
            status_code=409,
            content={"error": {"code": "conflict", "message": message}},
        )
    record = runner.get(execution_id)
    content = _to_response(record).model_dump() if record else {"status": "failed"}
    content["message"] = message
    return JSONResponse(status_code=200, content=content)


# Re-exported for tests that build a runner directly.
__all__ = ["router", "get_runner", "get_provider", "InMemoryEventPublisher"]
