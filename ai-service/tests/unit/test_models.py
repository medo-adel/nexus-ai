"""Per-role model resolution tests (swap-by-config seam)."""

from app.config import Settings
from app.llm.models import resolve_model


def test_agent_config_model_wins_over_everything():
    settings = Settings(model_supervisor="qwen3:8b")
    assert (
        resolve_model("supervisor", settings, agent_config_model="qwen2.5-coder:7b")
        == "qwen2.5-coder:7b"
    )


def test_per_role_env_override_beats_default():
    settings = Settings(model_supervisor="qwen2.5:14b-instruct")
    assert resolve_model("supervisor", settings) == "qwen2.5:14b-instruct"
    assert resolve_model("research", settings) == "qwen2.5-coder:7b"


def test_default_model_when_no_override():
    settings = Settings()
    assert resolve_model("planning", settings) == "qwen2.5-coder:7b"
    assert resolve_model("unknown-role", settings) == "qwen2.5-coder:7b"


def test_empty_override_is_ignored():
    settings = Settings(model_research="   ")
    assert resolve_model("research", settings) == "qwen2.5-coder:7b"
