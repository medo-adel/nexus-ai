"""Tool executor tests: permissions, approval gate, honest unavailability.

Proves by test (not prompt wording) that an agent cannot call a tool
outside its declared set, that email never sends without an approval,
and that unavailable tools report unavailable instead of fake success.
"""

import pytest
from helpers import FakeSMTP, StubDatabaseBackend

from app.config import Settings
from app.security.validation import ToolCallRequest
from app.tools import database as db_tool
from app.tools import email as email_tool
from app.tools.executor import ToolExecutor
from app.tools.web_search import UnavailableWebSearchProvider, WebSearchResultItem


def _executor(**overrides) -> ToolExecutor:
    defaults = dict(
        organization_id="org-1",
        execution_id="exec-1",
        settings=Settings(smtp_host="", smtp_username=""),
    )
    defaults.update(overrides)
    return ToolExecutor(**defaults)


@pytest.mark.asyncio
async def test_agent_cannot_call_tool_outside_declared_set():
    executor = _executor()
    # Planning's declared set is empty: it may NOT call email (email is
    # allowed for supervisor/research/documentation/analyst only).
    record = await executor.execute(
        "planning",
        ToolCallRequest(
            tool="email",
            arguments={
                "to": ["a@example.com"],
                "subject": "Hi",
                "body": "Hello",
                "approval_id": "appr-1",
            },
        ),
    )
    assert record.status == "refused"
    assert "may not call tool" in (record.error or "")
    # Research may use web_search, but NOT the read-only database tool.
    record = await executor.execute(
        "research",
        ToolCallRequest(
            tool="database_readonly",
            arguments={
                "template": "count_executions_by_status",
                "organization_id": "00000000-0000-0000-0000-000000000001",
            },
        ),
    )
    assert record.status == "refused"
    # Planning may NOT use web_search.
    record = await executor.execute(
        "planning",
        ToolCallRequest(tool="web_search", arguments={"query": "test"}),
    )
    assert record.status == "refused"


@pytest.mark.asyncio
async def test_unknown_tool_is_refused():
    executor = _executor()
    record = await executor.execute(
        "research",
        ToolCallRequest(tool="shell_exec", arguments={}),
    )
    assert record.status == "refused"


@pytest.mark.asyncio
async def test_email_without_approval_is_refused_and_never_sent():
    FakeSMTP.sent.clear()
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    executor = _executor(
        settings=settings,
        approved_approvals=set(),
        smtp_client_factory=FakeSMTP,
    )
    record = await executor.execute(
        "supervisor",
        ToolCallRequest(
            tool="email",
            arguments={
                "to": ["boss@example.com"],
                "subject": "Report",
                "body": "Here it is.",
                "approval_id": "appr-1",
            },
        ),
    )
    assert record.status == "refused"
    assert "approval" in (record.error or "").lower()
    assert FakeSMTP.sent == []


@pytest.mark.asyncio
async def test_email_with_approval_sends_via_smtp():
    FakeSMTP.sent.clear()
    settings = Settings(
        smtp_host="smtp.example.com",
        smtp_username="nexus@example.com",
        smtp_from_address="nexus@example.com",
    )
    executor = _executor(
        settings=settings,
        approved_approvals={"appr-1"},
        smtp_client_factory=FakeSMTP,
    )
    record = await executor.execute(
        "supervisor",
        ToolCallRequest(
            tool="email",
            arguments={
                "to": ["Boss@Example.com"],
                "subject": "Report",
                "body": "Here it is.",
                "approval_id": "appr-1",
            },
        ),
    )
    assert record.status == "ok", record.error
    assert len(FakeSMTP.sent) == 1
    assert FakeSMTP.sent[0]["to"] == "boss@example.com"


@pytest.mark.asyncio
async def test_email_without_smtp_config_reports_unavailable():
    settings = Settings(smtp_host="")
    executor = _executor(settings=settings, approved_approvals={"appr-1"})
    record = await executor.execute(
        "supervisor",
        ToolCallRequest(
            tool="email",
            arguments={
                "to": ["a@example.com"],
                "subject": "Hi",
                "body": "Hello",
                "approval_id": "appr-1",
            },
        ),
    )
    assert record.status == "unavailable"
    assert "not configured" in (record.error or "")


@pytest.mark.asyncio
async def test_web_search_unavailable_is_honest_not_fake():
    executor = _executor(
        web_search_provider=UnavailableWebSearchProvider("No provider key.")
    )
    record = await executor.execute(
        "research",
        ToolCallRequest(tool="web_search", arguments={"query": "Q4 sales"}),
    )
    assert record.status == "unavailable"
    assert record.result_summary == ""


@pytest.mark.asyncio
async def test_tool_call_limit_is_enforced():
    class OneResultProvider:
        async def search(self, query: str, max_results: int):
            from app.tools.web_search import WebSearchResult

            return WebSearchResult(
                available=True,
                query=query,
                results=[WebSearchResultItem(title="T", url="https://example.com")],
            )

    executor = _executor(
        web_search_provider=OneResultProvider(),
        max_calls_per_execution={"web_search": 1},
    )
    first = await executor.execute(
        "research", ToolCallRequest(tool="web_search", arguments={"query": "one"})
    )
    assert first.status == "ok"
    second = await executor.execute(
        "research", ToolCallRequest(tool="web_search", arguments={"query": "two"})
    )
    assert second.status == "refused"
    assert "limit" in (second.error or "")


def test_database_rejects_arbitrary_sql_and_unknown_templates():
    org = "11111111-1111-1111-1111-111111111111"
    with pytest.raises(db_tool.DatabaseValidationError):
        db_tool.validate_database_request(
            {"template": "DROP TABLE Executions", "parameters": {"organization_id": org}}
        )
    with pytest.raises(db_tool.DatabaseValidationError):
        db_tool.validate_database_request(
            {"template": "count_executions_by_status", "parameters": {"raw_sql": "SELECT 1"}}
        )
    with pytest.raises(db_tool.DatabaseValidationError):
        db_tool.validate_database_request(
            {
                "template": "count_executions_by_status",
                "parameters": {"organization_id": "not-a-uuid"},
            }
        )
    with pytest.raises(db_tool.DatabaseValidationError):
        db_tool.validate_database_request(
            {
                "template": "list_recent_executions",
                "parameters": {"organization_id": org, "limit": 999},
            }
        )


def test_database_accepts_allowlisted_template_parameterised():
    org = "11111111-1111-1111-1111-111111111111"
    request = db_tool.validate_database_request(
        {
            "template": "count_executions_by_status",
            "parameters": {"organization_id": org, "status": "Completed"},
        }
    )
    sql, params = db_tool.build_query(request)
    assert "?" in sql  # parameterised, never interpolated
    assert org in params
    assert "Completed" in params
    assert "DROP" not in sql


@pytest.mark.asyncio
async def test_database_tool_runs_allowlisted_template_via_backend():
    backend = StubDatabaseBackend()
    executor = _executor(database_backend=backend)
    record = await executor.execute(
        "database",
        ToolCallRequest(
            tool="database_readonly",
            arguments={
                "template": "count_executions_by_status",
                "parameters": {
                    "organization_id": "11111111-1111-1111-1111-111111111111",
                    "status": "Completed",
                },
            },
        ),
    )
    assert record.status == "ok", record.error
    assert backend.calls and backend.calls[0]["template"] == "count_executions_by_status"


def test_email_request_validation_rejects_bad_addresses():
    with pytest.raises(email_tool.EmailValidationError):
        email_tool.validate_email_request(
            {
                "to": ["not-an-email"],
                "subject": "Hi",
                "body": "Hello",
                "approval_id": "appr-1",
            }
        )
