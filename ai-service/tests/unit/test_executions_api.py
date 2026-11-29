"""Execution REST API tests (internal contract, stub LLM).

Uses the real FastAPI app via TestClient (lifespan runs: the runner is
built with a SQLite checkpointer in a tmp dir and RabbitMQ disabled).
No live Ollama, broker, or database is touched.
"""

import time

import pytest
from fastapi.testclient import TestClient
from helpers import StubLLMProvider


@pytest.fixture()
def client(tmp_path, monkeypatch):
    monkeypatch.setenv("NEXUS_RABBITMQ_ENABLED", "false")
    monkeypatch.setenv("NEXUS_CHECKPOINT_DB_PATH", str(tmp_path / "ckpt.sqlite"))
    # Import after env is set: create_app() reads settings at build time.
    from app.main import create_app

    app = create_app()
    app.state.llm_provider_factory = lambda: StubLLMProvider()
    with TestClient(app) as test_client:
        yield test_client


def _wait_for_status(client, execution_id, wanted, timeout=20.0):
    deadline = time.time() + timeout
    last = None
    while time.time() < deadline:
        response = client.get(f"/executions/{execution_id}")
        assert response.status_code == 200
        last = response.json()
        if last["status"] in wanted:
            return last
        time.sleep(0.1)
    raise AssertionError(f"execution {execution_id} never reached {wanted}: {last}")


def test_start_execution_returns_202_and_completes(client):
    response = client.post(
        "/executions",
        json={
            "organization_id": "org-1",
            "user_id": "user-1",
            "task": "Summarise Q4 sales.",
            "language": "en",
        },
    )
    assert response.status_code == 202, response.text
    body = response.json()
    assert body["status"] == "queued"
    execution_id = body["executionId"]

    final = _wait_for_status(client, execution_id, {"completed", "failed"})
    assert final["status"] == "completed", final
    assert [s["agentType"] for s in final["steps"]] == [
        "supervisor",
        "planning",
        "research",
        "analyst",
        "reviewer",
        "documentation",
    ]
    assert final["output"]["report"] == "Report written."
    assert final["tokenUsage"]["totalTokens"] == 6 * 30


def test_get_unknown_execution_reports_not_found(client):
    response = client.get("/executions/does-not-exist")
    assert response.status_code == 200
    assert response.json()["status"] == "not_found"


def test_cancel_unknown_execution_is_404(client):
    response = client.post("/executions/does-not-exist/cancel")
    assert response.status_code == 404


def test_resume_approval_when_not_waiting_is_409(client):
    response = client.post(
        "/executions",
        json={
            "organization_id": "org-1",
            "task": "Summarise Q4 sales.",
            "language": "en",
        },
    )
    execution_id = response.json()["executionId"]
    _wait_for_status(client, execution_id, {"completed", "failed"})
    response = client.post(
        f"/executions/{execution_id}/resume-approval",
        json={"approval_id": "appr-1", "decision": "approve"},
    )
    assert response.status_code == 409


def test_start_workflow_execution_via_rest_and_retry_is_409_when_not_failed(client):
    """Phase 6: POST /executions accepts workflow_definition; retry is 409 unless failed."""
    response = client.post(
        "/executions",
        json={
            "organization_id": "org-1",
            "user_id": "user-1",
            "task": "Weekly report.",
            "language": "en",
            "workflow_definition": {
                "name": "Weekly report",
                "mode": "sequential",
                "steps": [
                    {
                        "id": "step-1", "name": "Research", "agent_type": "research",
                        "depends_on": [],
                    },
                    {
                        "id": "step-2", "name": "Draft", "agent_type": "documentation",
                        "depends_on": ["step-1"],
                    },
                ],
            },
        },
    )
    assert response.status_code == 202, response.text
    execution_id = response.json()["executionId"]
    final = _wait_for_status(client, execution_id, {"completed", "failed"})
    assert final["status"] == "completed", final
    assert [s["agentType"] for s in final["steps"]] == ["research", "documentation"]

    retry = client.post(f"/executions/{execution_id}/retry")
    assert retry.status_code == 409, retry.text


def test_expire_approval_endpoint_validates_outcome(client):
    response = client.post(
        "/executions/does-not-exist/expire-approval",
        json={"outcome": "Maybe"},
    )
    assert response.status_code == 400
    response = client.post(
        "/executions/does-not-exist/expire-approval",
        json={"outcome": "Cancel"},
    )
    assert response.status_code == 409
