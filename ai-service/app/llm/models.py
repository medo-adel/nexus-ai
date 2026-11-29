"""Per-role model resolution — the swap-by-config seam.

Resolution priority for an agent's generation model:

1. The agent's active ``AgentConfig.llm_model`` sent by the .NET API at
   run start (per-agent model selection by config — docs/database/
   02-entities.md §6.2). This is the primary seam.
2. A per-role environment override (``NEXUS_MODEL_SUPERVISOR``,
   ``NEXUS_MODEL_PLANNING``, ``NEXUS_MODEL_RESEARCH``, ...). Empty means
   "no override". This is where a future general model for
   Supervisor / Planning / Research is enabled — BY EVALUATION
   (docs/roadmap/02-risks.md risk 1), never by hardcoding a model name
   here.
3. The configured default generation model
   (``NEXUS_OLLAMA_GENERATION_MODEL``, ``qwen2.5-coder:7b``).

Provider logic never hardcodes a model name. Unknown roles resolve to
the configured default (they are not an error — a new role must keep
working while its override is added).
"""

from __future__ import annotations

from app.config import Settings

# Agent types (the 9 agents) + the generic roles from Phase 2.
KNOWN_ROLES = frozenset(
    {
        "supervisor",
        "planning",
        "research",
        "developer",
        "database",
        "testing",
        "reviewer",
        "documentation",
        "analyst",
        "chat",
        "summarize",
        "extract",
        "classify",
        "code",
        "default",
    }
)

# Env-override field on Settings, per role.
_ROLE_OVERRIDE_FIELD = {
    "supervisor": "model_supervisor",
    "planning": "model_planning",
    "research": "model_research",
    "developer": "model_developer",
    "database": "model_database",
    "testing": "model_testing",
    "reviewer": "model_reviewer",
    "documentation": "model_documentation",
    "analyst": "model_analyst",
}


def resolve_model(
    role: str, config: Settings, agent_config_model: str | None = None
) -> str:
    """Return the generation model to use for ``role``.

    Priority: agent-config model (from .NET at run start) > per-role env
    override > configured default generation model.
    """
    if agent_config_model:
        return agent_config_model.strip()
    field = _ROLE_OVERRIDE_FIELD.get(role.lower())
    if field:
        override = getattr(config, field, "") or ""
        if override.strip():
            return override.strip()
    return config.ollama_generation_model


def resolve_embedding_model(config: Settings) -> str:
    """Return the configured embedding model."""
    return config.ollama_embedding_model
