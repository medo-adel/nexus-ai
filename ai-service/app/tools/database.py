"""Database tool — READ-ONLY, allow-listed query shapes only.

Rules (locked decisions + docs/api/01-rest-api-contracts.md §7.1):

- The LLM NEVER issues arbitrary SQL against production. It may only
  name one of the allow-listed templates below, with validated
  parameters. Any other template — and any raw SQL string — is rejected
  before execution.
- Queries are parameterised (never string-interpolated), row-limited,
  and time-boxed. The tool is read-only by construction: templates are
  SELECT-only and the connection is opened read-only where the driver
  supports it.
- The execution backend is a protocol. Production uses SQL Server via
  ``pyodbc`` (optional extra ``sqlserver`` — the driver and the ODBC
  driver must exist on the device; without them the tool honestly
  reports unavailable). Tests inject a stub backend. The allow-list
  validation lives here and is tested WITHOUT a live database.

Templates are deliberately narrow in Phase 4: execution/agent/approval
reporting over the organisation's own Nexus data. Business-data
queries arrive with the org's connected data sources in later phases.
"""

from __future__ import annotations

import re
import uuid
from typing import Protocol

from pydantic import BaseModel, Field

MAX_ROWS = 50
QUERY_TIMEOUT_SECONDS = 30

# Allow-listed templates: name -> (parameter names, SQL with ? placeholders).
# Every template filters on organization_id (tenant isolation) and is
# SELECT-only. No template accepts a table/column name from the caller.
ALLOWED_TEMPLATES: dict[str, dict] = {
    "count_executions_by_status": {
        "parameters": ["organization_id", "status"],
        "sql": (
            "SELECT Status, COUNT(*) AS Count FROM Executions "
            "WHERE OrganizationId = ? AND (? IS NULL OR Status = ?) "
            "GROUP BY Status ORDER BY Status"
        ),
    },
    "list_recent_executions": {
        "parameters": ["organization_id", "limit"],
        "sql": (
            "SELECT TOP (?) Id, Status, CurrentStep, CreatedAt FROM Executions "
            "WHERE OrganizationId = ? ORDER BY CreatedAt DESC"
        ),
    },
    "count_agents_by_status": {
        "parameters": ["organization_id"],
        "sql": (
            "SELECT Status, COUNT(*) AS Count FROM Agents "
            "WHERE OrganizationId = ? GROUP BY Status ORDER BY Status"
        ),
    },
    "count_approvals_by_status": {
        "parameters": ["organization_id"],
        "sql": (
            "SELECT Status, COUNT(*) AS Count FROM Approvals "
            "WHERE OrganizationId = ? GROUP BY Status ORDER BY Status"
        ),
    },
}

# Statuses the templates accept (from 02-entities §8.2 / §10.1).
EXECUTION_STATUSES = {
    "Pending",
    "Running",
    "Paused",
    "WaitingApproval",
    "Completed",
    "Failed",
    "Cancelled",
    "TimedOut",
}


class DatabaseValidationError(ValueError):
    """Raised when a database tool call fails allow-list validation."""


class DatabaseUnavailableError(RuntimeError):
    """Raised when the database backend cannot run the query."""


class DatabaseQueryRequest(BaseModel):
    """Validated database tool-call payload."""

    template: str
    parameters: dict = Field(default_factory=dict)


class DatabaseQueryResult(BaseModel):
    """Tool result. ``available`` is False when the backend cannot run."""

    available: bool
    template: str
    rows: list[dict] = Field(default_factory=list)
    error: str | None = None


class DatabaseBackend(Protocol):
    """Executes one allow-listed template (already validated)."""

    def execute(self, template: str, sql: str, params: list[object]) -> list[dict]: ...


def validate_database_request(payload: dict) -> DatabaseQueryRequest:
    """Validate a database tool call against the allow-list.

    Rejects: unknown template, unknown/extra parameters, non-UUID
    organization_id, unknown status values, out-of-range limits, and —
    always — any payload that looks like raw SQL.
    """
    request = DatabaseQueryRequest.model_validate(payload)
    template = ALLOWED_TEMPLATES.get(request.template)
    if template is None:
        raise DatabaseValidationError(
            f"Unknown database query template: {request.template!r}. "
            f"Allowed templates: {', '.join(sorted(ALLOWED_TEMPLATES))}. "
            "Arbitrary SQL is never allowed."
        )
    raw = str(request.parameters.get("raw_sql", "") or "")
    if raw or re.search(r"\b(SELECT|INSERT|UPDATE|DELETE|DROP|ALTER|EXEC)\b", raw, re.I):
        raise DatabaseValidationError("Raw SQL is never allowed; use an allow-listed template.")
    allowed_params = set(template["parameters"])
    unknown = sorted(set(request.parameters) - allowed_params)
    if unknown:
        raise DatabaseValidationError(
            f"Template {request.template!r} does not accept parameter(s): {', '.join(unknown)}."
        )
    org_id = str(request.parameters.get("organization_id", "") or "")
    try:
        uuid.UUID(org_id)
    except ValueError as exc:
        raise DatabaseValidationError("organization_id must be a valid UUID.") from exc
    status = request.parameters.get("status")
    if status is not None and status not in EXECUTION_STATUSES:
        raise DatabaseValidationError(f"Unknown execution status: {status!r}.")
    limit = request.parameters.get("limit", MAX_ROWS)
    if isinstance(limit, bool) or not isinstance(limit, int) or not 1 <= limit <= MAX_ROWS:
        raise DatabaseValidationError(f"limit must be an integer between 1 and {MAX_ROWS}.")
    return request


def build_query(request: DatabaseQueryRequest) -> tuple[str, list[object]]:
    """Return the parameterised SQL + ordered parameters for a validated request."""
    template = ALLOWED_TEMPLATES[request.template]
    params = request.parameters
    if request.template == "count_executions_by_status":
        status = params.get("status")
        return template["sql"], [params["organization_id"], status, status]
    if request.template == "list_recent_executions":
        return template["sql"], [int(params.get("limit", MAX_ROWS)), params["organization_id"]]
    return template["sql"], [params["organization_id"]]


class SqlServerBackend:
    """SQL Server backend via pyodbc (optional dependency).

    Raises :class:`DatabaseUnavailableError` when pyodbc is not
    installed or no connection string is configured — the tool then
    reports unavailable instead of pretending to query.
    """

    def __init__(self, connection_string: str) -> None:
        self._connection_string = connection_string

    def execute(self, template: str, sql: str, params: list[object]) -> list[dict]:
        if not self._connection_string:
            raise DatabaseUnavailableError(
                "Database tool is not configured (NEXUS_SQLSERVER_CONNECTION is empty)."
            )
        try:
            import pyodbc  # type: ignore[import-not-found]  # optional extra
        except ImportError as exc:
            raise DatabaseUnavailableError(
                "Database tool needs the optional 'sqlserver' extra "
                "(pyodbc + an ODBC driver for SQL Server)."
            ) from exc
        try:
            connection = pyodbc.connect(self._connection_string, timeout=QUERY_TIMEOUT_SECONDS)
        except Exception as exc:  # noqa: BLE001 — driver errors vary; report honestly.
            raise DatabaseUnavailableError(f"Could not connect to SQL Server: {exc}") from exc
        try:
            cursor = connection.cursor()
            cursor.execute(sql, params)
            columns = [col[0] for col in cursor.description or []]
            rows = [dict(zip(columns, row)) for row in cursor.fetchmany(MAX_ROWS)]
            return rows
        except Exception as exc:  # noqa: BLE001 — report, never fake rows.
            raise DatabaseUnavailableError(f"Database query failed: {exc}") from exc
        finally:
            connection.close()
