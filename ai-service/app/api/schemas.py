"""Shared Pydantic schemas for the AI service API.

Error shape mirrors the .NET error envelope::

    {"error": {"code": ..., "message": ..., "details": ...,
               "traceId": ..., "timestamp": ...}}

Health responses are NOT wrapped in the error envelope.
"""

from __future__ import annotations

from typing import Literal

from pydantic import BaseModel, Field


class DependencyCheck(BaseModel):
    """One dependency probe result inside a readiness response."""

    status: Literal["healthy", "unhealthy", "unknown"]
    latencyMs: int = Field(ge=0)
    details: str = ""


class HealthResponse(BaseModel):
    """GET /health — liveness: the process is up."""

    status: Literal["healthy"] = "healthy"
    service: str = "nexus-ai-service"
    version: str = "0.4.0"
    timestamp: str
    correlationId: str


class ReadinessResponse(BaseModel):
    """GET /ready — readiness: this service + its dependencies."""

    status: Literal["healthy", "degraded"]
    service: str = "nexus-ai-service"
    version: str = "0.4.0"
    timestamp: str
    correlationId: str
    dependencies: dict[str, DependencyCheck]


class ErrorBody(BaseModel):
    """Inner ``error`` object of the .NET-style error envelope."""

    code: str
    message: str
    details: str | None = None
    traceId: str | None = None
    timestamp: str


class ErrorResponse(BaseModel):
    """Error envelope: ``{"error": {...}}``."""

    error: ErrorBody


# --- Phase 4: internal execution API ---------------------------------


class ExecutionStartRequest(BaseModel):
    """POST /executions — start an execution (internal, from .NET)."""

    execution_id: str | None = None
    organization_id: str
    user_id: str | None = None
    task: str
    input: dict = Field(default_factory=dict)
    language: str = "ar"
    # Agent-config snapshots from .NET (agent type -> config fields).
    agent_configs: dict = Field(default_factory=dict)
    approved_approvals: list[str] = Field(default_factory=list)
    max_iterations: int | None = None
    max_execution_seconds: int | None = None
    # Phase 6: raw workflow definition dict; when present the runner
    # builds the workflow graph instead of the ad-hoc graph.
    workflow_definition: dict | None = None


class StepSummary(BaseModel):
    """One step inside an execution status response."""

    stepId: str
    agentType: str
    status: str
    summary: str = ""
    errorCode: str | None = None
    errorMessage: str | None = None
    promptTokens: int = 0
    completionTokens: int = 0


class ExecutionStatusResponse(BaseModel):
    """GET /executions/{id} — run status, steps, token usage, output."""

    executionId: str
    organizationId: str
    status: str
    currentAgent: str | None = None
    steps: list[StepSummary] = Field(default_factory=list)
    tokenUsage: dict = Field(default_factory=dict)
    output: dict = Field(default_factory=dict)
    error: str | None = None
    pendingApproval: dict | None = None


class ApprovalResumeRequest(BaseModel):
    """POST /executions/{id}/resume-approval — .NET approval decision."""

    approval_id: str
    decision: str  # approve | reject | request_modification
    comment: str | None = None
    # Phase 6 (two approvers): the deciding user's id, and — when the
    # .NET side knows it — how many distinct approvals the approval
    # already has (the durable count, trusted after a runner restart).
    approver_user_id: str | None = None
    approvals_received_count: int | None = None


class ExpireApprovalRequest(BaseModel):
    """POST /executions/{id}/expire-approval — .NET approval expiry."""

    outcome: str = "Cancel"  # Cancel | Pause
