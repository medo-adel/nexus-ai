"""NEXUS AI service — FastAPI entrypoint (Phase 4: Agent Engine).

Internal-only service on port 8000. Provides:

- GET /            — service identity
- GET /health     — liveness (process up)
- GET /ready      — readiness (Ollama / Qdrant / .NET API probes)
- POST /executions, GET /executions/{id}, POST .../cancel,
  POST .../resume-approval — internal execution API (see
  app/api/routes/executions.py; the .NET API is the only caller)

Cross-cutting behaviour:

- Correlation ID: accepts ``X-Correlation-Id``, generates a UUID when
  absent, echoes it on the response, stores it on ``request.state`` and
  includes it in logs and health responses.
- Errors: every error is returned in the .NET-style envelope
  ``{"error": {"code", "message", "details", "traceId", "timestamp"}}``.
  Health responses are NOT wrapped in it.
- Logging: structlog, level from ``NEXUS_LOG_LEVEL`` (.NET-style names
  such as ``Information`` are mapped to stdlib levels).
- Lifespan: builds the LLM provider, the event publisher (RabbitMQ
  when enabled, in-memory fallback with a loud warning otherwise), the
  execution runner (SQLite checkpoints), and — when the broker is
  reachable — the RabbitMQ command consumer thread.
"""

from __future__ import annotations

import asyncio
import logging
import uuid
from contextlib import asynccontextmanager
from datetime import datetime, timezone

import structlog
from fastapi import FastAPI, Request
from fastapi.exceptions import RequestValidationError
from fastapi.responses import JSONResponse
from starlette.exceptions import HTTPException as StarletteHTTPException

from app.api.routes import executions as executions_routes
from app.api.routes import health as health_routes
from app.api.routes import knowledge as knowledge_routes
from app.api.schemas import ErrorBody, ErrorResponse
from app.config import get_settings
from app.graph.runner import ExecutionRunner
from app.llm.ollama import OllamaProvider
from app.llm.provider import LLMUnavailableError
from app.messaging.consumer import ExecutionCommandConsumer, IngestionCommandConsumer
from app.messaging.publisher import InMemoryEventPublisher, RabbitMQEventPublisher
from app.rag.embeddings import EmbeddingService
from app.rag.ingestion import IngestionPipeline
from app.rag.retrieval import Retriever
from app.rag.vector_store import QdrantVectorStore

SERVICE = "nexus-ai-service"
VERSION = "0.4.0"

# .NET-style log level names -> stdlib levels.
_LOG_LEVELS = {
    "TRACE": logging.DEBUG,
    "DEBUG": logging.DEBUG,
    "INFORMATION": logging.INFO,
    "WARNING": logging.WARNING,
    "ERROR": logging.ERROR,
    "CRITICAL": logging.CRITICAL,
}


def configure_logging(level_name: str) -> None:
    """Configure structlog + stdlib logging from a .NET-style level name."""
    level = _LOG_LEVELS.get(level_name.strip().upper(), logging.INFO)
    logging.basicConfig(level=level, format="%(message)s")
    structlog.configure(
        processors=[
            structlog.contextvars.merge_contextvars,
            structlog.processors.add_log_level,
            structlog.processors.TimeStamper(fmt="iso"),
            structlog.processors.JSONRenderer(),
        ],
        wrapper_class=structlog.make_filtering_bound_logger(level),
        logger_factory=structlog.PrintLoggerFactory(),
        cache_logger_on_first_use=True,
    )


def _now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _error_response(
    status_code: int, code: str, message: str, trace_id: str, details: str | None = None
) -> JSONResponse:
    body = ErrorResponse(
        error=ErrorBody(
            code=code,
            message=message,
            details=details,
            traceId=trace_id,
            timestamp=_now_iso(),
        )
    )
    return JSONResponse(status_code=status_code, content=body.model_dump())


def create_app() -> FastAPI:
    """Build the FastAPI application (factory, so tests can build it fresh)."""
    settings = get_settings()
    configure_logging(settings.log_level)
    logger = structlog.get_logger("nexus-ai-service")

    @asynccontextmanager
    async def lifespan(app: FastAPI):  # type: ignore[no-untyped-def]
        """Build the runner (provider + publisher + SQLite checkpoints) and,
        when the broker is reachable, start the command consumer thread."""
        provider = OllamaProvider(settings)
        if settings.rabbitmq_enabled:
            publisher: object = RabbitMQEventPublisher(settings)
        else:
            logger.warning(
                "rabbitmq_disabled",
                message="NEXUS_RABBITMQ_ENABLED=false — events stay in-memory only.",
            )
            publisher = InMemoryEventPublisher()
        runner = ExecutionRunner(provider, publisher, settings)  # type: ignore[arg-type]
        await runner.__aenter__()
        app.state.runner = runner
        # Tests may pre-set a stub provider factory before startup; only
        # install the real Ollama factory when none was provided.
        if getattr(app.state, "llm_provider_factory", None) is None:
            app.state.llm_provider_factory = lambda: OllamaProvider(settings)
        # Phase 5: RAG retriever (Research node) + ingestion pipeline.
        # Built best-effort: if Qdrant/Ollama are unreachable the service
        # still starts and knowledge questions fail honestly with
        # retrieval_unavailable / embedding_failed — never a fake answer.
        try:
            _embeddings = EmbeddingService(
                provider,
                model=settings.ollama_embedding_model,
                vector_size=settings.qdrant_vector_size,
            )
            _store = QdrantVectorStore(
                url=settings.qdrant_url, vector_size=settings.qdrant_vector_size
            )
            _store.ensure_collections()
            runner.set_retriever(Retriever(_embeddings, _store))
            app.state.retriever = runner._retriever  # noqa: SLF001 — lifespan wiring only
            logger.info("rag_retriever_ready", vector_size=settings.qdrant_vector_size)
        except Exception as exc:  # noqa: BLE001 — RAG down: REST + graph still work.
            logger.warning(
                "rag_retriever_not_ready",
                error=str(exc),
                message="Qdrant/Ollama unreachable — knowledge retrieval unavailable.",
            )
            app.state.retriever = None
        consumer = None
        ingestion_consumer = None
        if settings.rabbitmq_enabled:
            try:
                loop = asyncio.get_running_loop()
                consumer = ExecutionCommandConsumer(settings, runner, loop)
                consumer.start_in_thread()
                logger.info("command_consumer_started")
            except Exception as exc:  # noqa: BLE001 — broker down: REST still works; log loudly.
                logger.warning(
                    "command_consumer_not_started",
                    error=str(exc),
                    message="RabbitMQ unreachable — execution commands via REST only.",
                )
            try:
                loop = asyncio.get_running_loop()

                def _pipeline_factory(data: dict) -> IngestionPipeline:
                    chunking = data.get("chunking", {}) or {}
                    return IngestionPipeline(
                        EmbeddingService(
                            provider,
                            model=str(
                                data.get("embeddingModel", settings.ollama_embedding_model)
                            ),
                            vector_size=settings.qdrant_vector_size,
                        ),
                        QdrantVectorStore(
                            url=settings.qdrant_url, vector_size=settings.qdrant_vector_size
                        ),
                        chunk_tokens=int(chunking.get("chunkTokens", settings.rag_chunk_tokens)),
                        overlap_tokens=int(
                            chunking.get("overlapTokens", settings.rag_overlap_tokens)
                        ),
                    )

                ingestion_consumer = IngestionCommandConsumer(
                    settings, _pipeline_factory, publisher, loop
                )
                ingestion_consumer.start_in_thread()
                logger.info("ingestion_consumer_started")
            except Exception as exc:  # noqa: BLE001 — broker down: REST ingest still works.
                logger.warning(
                    "ingestion_consumer_not_started",
                    error=str(exc),
                    message="RabbitMQ unreachable — ingestion commands via REST only.",
                )
        try:
            yield
        finally:
            await runner.__aexit__(None, None, None)

    app = FastAPI(title=SERVICE, version=VERSION, lifespan=lifespan)

    @app.middleware("http")
    async def correlation_id_middleware(request: Request, call_next):  # type: ignore[no-untyped-def]
        correlation_id = request.headers.get("X-Correlation-Id") or str(uuid.uuid4())
        request.state.correlation_id = correlation_id
        structlog.contextvars.bind_contextvars(correlation_id=correlation_id)
        try:
            response = await call_next(request)
        finally:
            structlog.contextvars.unbind_contextvars("correlation_id")
        response.headers["X-Correlation-Id"] = correlation_id
        return response

    @app.exception_handler(StarletteHTTPException)
    async def http_exception_handler(request: Request, exc: StarletteHTTPException):  # type: ignore[no-untyped-def]
        trace_id = str(getattr(request.state, "correlation_id", "unknown"))
        return _error_response(
            status_code=exc.status_code,
            code=f"HTTP_{exc.status_code}",
            message=str(exc.detail),
            trace_id=trace_id,
        )

    @app.exception_handler(RequestValidationError)
    async def validation_exception_handler(request: Request, exc: RequestValidationError):  # type: ignore[no-untyped-def]
        trace_id = str(getattr(request.state, "correlation_id", "unknown"))
        return _error_response(
            status_code=422,
            code="VALIDATION_ERROR",
            message="Request validation failed",
            trace_id=trace_id,
            details=str(exc),
        )

    @app.exception_handler(LLMUnavailableError)
    async def llm_unavailable_handler(request: Request, exc: LLMUnavailableError):  # type: ignore[no-untyped-def]
        trace_id = str(getattr(request.state, "correlation_id", "unknown"))
        return _error_response(
            status_code=503,
            code="LLM_UNAVAILABLE",
            message=str(exc),
            trace_id=trace_id,
        )

    @app.exception_handler(Exception)
    async def unhandled_exception_handler(request: Request, exc: Exception):  # type: ignore[no-untyped-def]
        trace_id = str(getattr(request.state, "correlation_id", "unknown"))
        logger.error("unhandled_error", error=str(exc), trace_id=trace_id)
        return _error_response(
            status_code=500,
            code="INTERNAL_ERROR",
            message="An unexpected error occurred",
            trace_id=trace_id,
        )

    app.include_router(health_routes.router)
    app.include_router(executions_routes.router)
    app.include_router(knowledge_routes.router)

    @app.get("/")
    async def root(request: Request) -> dict:
        return {"service": SERVICE, "version": VERSION, "status": "ok"}

    return app


app = create_app()
