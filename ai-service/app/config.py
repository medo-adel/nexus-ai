"""Application configuration (Pydantic Settings).

All settings come from environment variables with the ``NEXUS_`` prefix.
Canonical variable names (see ``.env.example``):

- NEXUS_ENVIRONMENT
- NEXUS_AI_SERVICE_URL
- NEXUS_OLLAMA_URL
- NEXUS_OLLAMA_GENERATION_MODEL
- NEXUS_OLLAMA_EMBEDDING_MODEL
- NEXUS_OLLAMA_TIMEOUT_SECONDS
- NEXUS_QDRANT_URL
- NEXUS_API_URL
- NEXUS_LOG_LEVEL

Phase 4 additions:

- Per-role model overrides: ``NEXUS_MODEL_SUPERVISOR``,
  ``NEXUS_MODEL_PLANNING``, ``NEXUS_MODEL_RESEARCH`` (and one per agent
  type). Empty/absent means "use the default generation model". This is
  the seam for the future general model (``qwen2.5:14b-instruct`` /
  ``qwen3:8b``) — it is chosen BY EVALUATION (see ``docs/handover/
  phase4.md``), never by hardcoding a switch here.
- ``NEXUS_RABBITMQ_*`` — broker for execution commands / events.
- ``NEXUS_CHECKPOINT_DB_PATH`` — SQLite file for LangGraph checkpoints.
- ``NEXUS_SMTP_*`` — outbound email (Email tool). No host configured
  means the Email tool honestly reports unavailable; it never pretends
  to send.
- ``NEXUS_SQLSERVER_CONNECTION`` — read-only Database tool connection.
  Empty means the tool honestly reports unavailable.
- ``NEXUS_WEB_SEARCH_MAX_RESULTS`` / ``NEXUS_WEB_SEARCH_TIMEOUT_SECONDS``.

Model names come ONLY from config — never hardcoded in provider logic.
The defaults below name the models, which is the swap-by-config seam:
changing the env var changes the model without a code change.

Secrets: the SMTP password and RabbitMQ password ARE secrets. They are
read from env only, never logged (``model_dump_safe()`` redacts them)
and never placed in prompts.
"""

from __future__ import annotations

from pydantic_settings import BaseSettings, SettingsConfigDict


class Settings(BaseSettings):
    """NEXUS AI service settings, sourced from the environment."""

    model_config = SettingsConfigDict(env_prefix="NEXUS_", extra="ignore")

    environment: str = "Development"
    ai_service_url: str = "http://localhost:8000"
    ollama_url: str = "http://localhost:11434"
    ollama_generation_model: str = "qwen2.5-coder:7b"
    ollama_embedding_model: str = "nomic-embed-text:latest"
    ollama_timeout_seconds: int = 120
    qdrant_url: str = "http://localhost:6333"
    api_url: str = "http://localhost:5000"
    log_level: str = "Information"

    # --- Phase 4: per-role model overrides (empty = default generation model) ---
    model_supervisor: str = ""
    model_planning: str = ""
    model_research: str = ""
    model_developer: str = ""
    model_database: str = ""
    model_testing: str = ""
    model_reviewer: str = ""
    model_documentation: str = ""
    model_analyst: str = ""

    # --- Phase 5: RAG / memory ---
    # Vector size is CONFIGURABLE (ADR-011): nomic-embed-text is EXPECTED
    # 768, but that was flagged open in Phase 1 — verify against the
    # running model on Mohamed's device before trusting it.
    qdrant_vector_size: int = 768
    qdrant_knowledge_collection: str = "knowledge_chunks"
    qdrant_memories_collection: str = "memories"
    # Shared volume where .NET stores uploaded bytes (mounted in both
    # containers; see docker-compose.yml knowledge-data volume).
    knowledge_storage_path: str = "/app/data/knowledge"
    rag_chunk_tokens: int = 1000
    rag_overlap_tokens: int = 200
    rag_top_k: int = 5

    # --- Phase 4: RabbitMQ (execution commands in, execution events out) ---
    rabbitmq_enabled: bool = True
    rabbitmq_host: str = "localhost"
    rabbitmq_port: int = 5672
    rabbitmq_username: str = "guest"
    rabbitmq_password: str = ""

    # --- Phase 4: LangGraph checkpoints (durable, SQLite file) ---
    checkpoint_db_path: str = "./data/checkpoints.sqlite"

    # --- Phase 4: SMTP for the Email tool (empty host = tool unavailable) ---
    smtp_host: str = ""
    smtp_port: int = 587
    smtp_username: str = ""
    smtp_password: str = ""
    smtp_from_address: str = ""
    smtp_use_tls: bool = True

    # --- Phase 4: read-only Database tool (empty host = tool unavailable) ---
    sqlserver_connection: str = ""

    # --- Phase 4: Web Search tool ---
    web_search_max_results: int = 5
    web_search_timeout_seconds: int = 15

    # --- Phase 4: execution limits (defaults from 02-entities §6.2 / §7.1) ---
    max_execution_seconds: int = 3600
    max_iterations: int = 50

    def model_dump_safe(self) -> dict:
        """Return settings as a dict safe to log (secrets redacted)."""
        data = self.model_dump()
        for secret_field in ("rabbitmq_password", "smtp_password"):
            if data.get(secret_field):
                data[secret_field] = "***REDACTED***"
        return data


def get_settings() -> Settings:
    """Return a fresh Settings instance read from the environment."""
    return Settings()


# Module-level instance used by the app; tests may override via env vars
# or by constructing their own Settings and passing it explicitly.
settings = get_settings()
