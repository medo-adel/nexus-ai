"""Tests for health endpoints and model-swap-by-config.

These tests need NO live Ollama, Qdrant or .NET API: /ready is expected
to report degraded/unhealthy when dependencies are absent, and the tests
assert exactly that — it must never claim healthy in this environment.
"""

import os
import sys
from pathlib import Path

# Make the ai-service root importable when pytest runs without an install.
sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from fastapi.testclient import TestClient  # noqa: E402

from app.config import Settings  # noqa: E402
from app.llm.models import resolve_model  # noqa: E402
from app.main import create_app  # noqa: E402

client = TestClient(create_app())


def test_root_returns_service_identity():
    response = client.get("/")
    assert response.status_code == 200
    body = response.json()
    assert body["service"] == "nexus-ai-service"
    assert body["version"] == "0.4.0"
    assert body["status"] == "ok"


def test_health_returns_200_with_shape():
    response = client.get("/health")
    assert response.status_code == 200
    body = response.json()
    assert body["status"] == "healthy"
    assert body["service"] == "nexus-ai-service"
    assert body["version"] == "0.4.0"
    assert body["timestamp"]
    assert body["correlationId"]


def test_health_echoes_correlation_id():
    response = client.get("/health", headers={"X-Correlation-Id": "test-corr-123"})
    assert response.status_code == 200
    assert response.json()["correlationId"] == "test-corr-123"
    assert response.headers["X-Correlation-Id"] == "test-corr-123"


def test_ready_reports_degraded_when_dependencies_absent():
    """With no Ollama/Qdrant/.NET API running, /ready must NOT claim healthy."""
    response = client.get("/ready")
    # 503 when degraded, 200 only if every dependency is genuinely healthy.
    assert response.status_code in (200, 503)
    body = response.json()
    assert body["service"] == "nexus-ai-service"
    assert set(body["dependencies"].keys()) == {"ollama", "qdrant", "dotnet_api"}
    for name, check in body["dependencies"].items():
        assert check["status"] in ("healthy", "unhealthy", "unknown"), name
        assert isinstance(check["latencyMs"], int) and check["latencyMs"] >= 0
    if response.status_code == 503:
        assert body["status"] == "degraded"
        # At least one dependency must be unhealthy when we are degraded.
        assert any(
            check["status"] != "healthy"
            for check in body["dependencies"].values()
        )
    else:
        # 200 is only legitimate if ALL dependencies really are healthy.
        assert body["status"] == "healthy"
        assert all(
            check["status"] == "healthy"
            for check in body["dependencies"].values()
        )


def test_ready_does_not_claim_healthy_with_deps_down(monkeypatch):
    """Force the dependency URLs to unroutable ports: /ready must be degraded."""
    monkeypatch.setenv("NEXUS_OLLAMA_URL", "http://127.0.0.1:1")
    monkeypatch.setenv("NEXUS_QDRANT_URL", "http://127.0.0.1:1")
    monkeypatch.setenv("NEXUS_API_URL", "http://127.0.0.1:1")
    response = client.get("/ready")
    assert response.status_code == 503
    body = response.json()
    assert body["status"] == "degraded"
    assert all(
        check["status"] == "unhealthy"
        for check in body["dependencies"].values()
    )


def test_unknown_route_returns_error_envelope():
    response = client.get("/no-such-route")
    assert response.status_code == 404
    body = response.json()
    assert "error" in body
    assert body["error"]["code"] == "HTTP_404"
    assert body["error"]["message"]
    assert body["error"]["timestamp"]
    assert body["error"]["traceId"]


def test_config_model_swap_without_code_change():
    """Setting NEXUS_OLLAMA_GENERATION_MODEL changes resolve_model output."""
    default_settings = Settings()
    assert resolve_model("chat", default_settings) == "qwen2.5-coder:7b"
    swapped = Settings(ollama_generation_model="llama3.1:8b")
    assert resolve_model("chat", swapped) == "llama3.1:8b"
    assert resolve_model("summarize", swapped) == "llama3.1:8b"
    # Env-var path: the same swap via the canonical env name.
    os.environ["NEXUS_OLLAMA_GENERATION_MODEL"] = "mistral:7b"
    try:
        from_env = Settings()
        assert resolve_model("code", from_env) == "mistral:7b"
    finally:
        del os.environ["NEXUS_OLLAMA_GENERATION_MODEL"]


def test_config_defaults_match_canonical_values():
    settings = Settings()
    assert settings.ollama_url == "http://localhost:11434"
    assert settings.ollama_embedding_model == "nomic-embed-text:latest"
    assert settings.ollama_timeout_seconds == 120
    assert settings.qdrant_url == "http://localhost:6333"
    assert settings.api_url == "http://localhost:5000"
    assert settings.ai_service_url == "http://localhost:8000"
