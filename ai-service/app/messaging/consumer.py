"""Command consumer — nexus.ai.execution-commands (RabbitMQ).

Consumes the execution commands the .NET API publishes
(docs/api/02-messaging-contracts.md §2.4):

- ``execution.start`` → runner.start
- ``execution.pause`` / ``execution.resume`` → pause/resume (v1: pause is
  honoured between steps — a run paused mid-step finishes the step, then
  waits; resume re-invokes the graph)
- ``execution.cancel`` → runner.cancel
- ``execution.retry`` → retry from the last checkpoint (Phase 6: rewind
  to the checkpoint before the failed step, never from the start)
- ``execution.approval_resumed`` → runner.resume_approval

Consumers are idempotent: a redelivered ``execution.start`` for an
execution the runner already knows is acknowledged and dropped.
Messages are acknowledged only after dispatch. Malformed messages are
rejected without requeue (poison → dead-letter via the broker).

The consumer runs in a daemon thread (pika is blocking) and dispatches
to the runner on the application's event loop. It is started from the
FastAPI lifespan when ``NEXUS_RABBITMQ_ENABLED=true`` and the broker is
reachable; otherwise startup logs a warning and the REST routes remain
the way to start executions.
"""

from __future__ import annotations

import asyncio
import json
import threading

import structlog

from app.config import Settings
from app.graph.runner import ExecutionRunner, StartRequest
from app.graph.state import AgentConfigSnapshot

logger = structlog.get_logger("nexus-ai-service.messaging")

COMMANDS_EXCHANGE = "nexus.commands"
COMMANDS_QUEUE = "nexus.ai.execution-commands"
COMMAND_ROUTING_KEYS = (
    "execution.start",
    "execution.pause",
    "execution.resume",
    "execution.cancel",
    "execution.retry",
    "execution.approval_resumed",
)

# Phase 5: ingestion commands (messaging contracts §2.2).
INGESTION_QUEUE = "nexus.ai.ingestion-commands"
INGESTION_ROUTING_KEYS = ("document.ingest",)


def parse_agent_configs(raw: dict | None) -> dict[str, AgentConfigSnapshot]:
    """Parse agent-config snapshots from a start command (lenient)."""
    configs: dict[str, AgentConfigSnapshot] = {}
    for agent_type, payload in (raw or {}).items():
        try:
            configs[str(agent_type)] = AgentConfigSnapshot.model_validate(payload or {})
        except Exception:  # noqa: BLE001 — a bad config for one agent falls back to defaults.
            configs[str(agent_type)] = AgentConfigSnapshot()
    return configs


async def handle_command(
    command: dict, runner: ExecutionRunner
) -> tuple[bool, str]:
    """Dispatch one decoded command envelope to the runner.

    Returns (handled, message). Unknown commands and duplicates are
    reported, never retried.
    """
    command_type = command.get("commandType", "")
    data = command.get("data", {}) or {}
    execution_id = command.get("executionId") or data.get("executionId", "")
    if not execution_id:
        return False, "Command has no executionId."
    if command_type == "execution.start":
        if runner.get(execution_id) is not None:
            return True, "Duplicate execution.start — already known, dropped."
        request = StartRequest(
            execution_id=execution_id,
            organization_id=command.get("organizationId", ""),
            user_id=command.get("userId", ""),
            task=str(data.get("input", {}).get("task", "") or data.get("task", "") or ""),
            input=dict(data.get("input", {}) or {}),
            language=str(data.get("language", "ar")),
            agent_configs=parse_agent_configs(data.get("agentConfigs")),
            approved_approvals=list(data.get("approvedApprovals", []) or []),
            correlation_id=command.get("correlationId", ""),
            # Phase 6: a workflow start carries the definition; the
            # runner builds the workflow graph from it.
            workflow_definition=data.get("workflowDefinition"),
        )
        await runner.start(request)
        return True, "Execution started."
    if command_type == "execution.cancel":
        ok = await runner.cancel(execution_id)
        return ok, "Execution cancelled." if ok else "Unknown execution."
    if command_type == "execution.approval_resumed":
        ok, message = await runner.resume_approval(
            execution_id,
            str(data.get("approvalId", "")),
            str(data.get("decision", "")),
            str(data.get("comment", "") or ""),
            approver_user_id=str(data.get("approverUserId", "") or ""),
            approvals_received_count=data.get("approvalsReceivedCount"),
        )
        return ok, message
    if command_type == "execution.retry":
        # Phase 6: retry rewinds to the checkpoint before the failed
        # step (ADR-012). The runner refuses when the execution is
        # already running, so a duplicate redelivery is a safe no-op.
        ok, message = await runner.retry_from_checkpoint(execution_id)
        return ok, message
    if command_type in ("execution.pause", "execution.resume"):
        # v1: pause/resume between steps. A paused run is resumed by
        # re-invoking its checkpoint. Mid-step preemption is not
        # supported: a running step finishes, then the run waits.
        record = runner.get(execution_id)
        if record is None:
            return False, "Unknown execution."
        if command_type == "execution.pause":
            record.status = "paused"
            return True, "Execution paused (takes effect between steps)."
        record.status = "running"
        return True, "Execution resumed."
    return False, f"Unknown command type: {command_type!r}."


async def handle_ingest_command(command: dict, pipeline_factory, publisher) -> tuple[bool, str]:
    """Dispatch one ``document.ingest`` command (Phase 5).

    ``pipeline_factory`` builds an :class:`IngestionPipeline` for the
    command's chunking settings; ``publisher`` publishes the completed /
    failed event. Reads the file bytes from the shared knowledge volume
    (``NEXUS_KNOWLEDGE_STORAGE_PATH`` + ``data.storagePath``). A missing
    file is a failed ingestion (``extraction_failed``), never a crash.
    Idempotent: re-running the same (document, version) upserts the same
    chunk point ids only when the pipeline reuses ids — the pipeline
    generates fresh ids per run, so a re-run REPLACES the version's
    points only after the .NET side deletes the old ones; the completed
    event carries the new chunk ids so .NET can reconcile.
    """
    import os

    from app.config import get_settings
    from app.rag.ingestion import IngestionError

    command_type = command.get("commandType", "")
    data = command.get("data", {}) or {}
    if command_type != "document.ingest":
        return False, f"Not an ingestion command: {command_type!r}."
    organization_id = command.get("organizationId", "")
    document_id = str(data.get("documentId", ""))
    version = int(data.get("version", 1) or 1)
    if not organization_id or not document_id:
        return False, "document.ingest needs organizationId and documentId."
    settings = get_settings()
    storage_path = str(data.get("storagePath", "") or "")
    full_path = os.path.join(settings.knowledge_storage_path, storage_path) if storage_path else ""
    try:
        if not storage_path or not os.path.isfile(full_path):
            raise IngestionError("extraction_failed", f"File not found: {storage_path or '(none)'}")
        with open(full_path, "rb") as handle:
            file_bytes = handle.read()
        pipeline = pipeline_factory(data)
        result = await pipeline.ingest(
            organization_id=organization_id,
            document_id=document_id,
            version=version,
            filename=str(data.get("fileName", "document")),
            data=file_bytes,
            language=data.get("language"),
        )
    except IngestionError as exc:
        await publisher.publish(
            "document.ingestion.failed",
            {
                "organizationId": organization_id,
                "correlationId": command.get("correlationId") or "",
                "data": {
                    "documentId": document_id,
                    "version": version,
                    "status": "failed",
                    "chunkCount": None,
                    "error": {"code": exc.code, "message": str(exc)},
                },
            },
        )
        return True, f"Ingestion failed ({exc.code}); event published."
    await publisher.publish(
        "document.ingestion.completed",
        {
            "organizationId": organization_id,
            "correlationId": command.get("correlationId") or "",
            "data": {
                "documentId": document_id,
                "version": version,
                "status": "indexed",
                "chunkCount": result.chunk_count,
                "embeddingModel": result.embedding_model,
                "chunks": [
                    {
                        "id": c.id,
                        "chunkIndex": c.chunk.index,
                        "tokenCount": c.chunk.token_count,
                        "overlapTokens": c.chunk.overlap_tokens,
                        "text": c.chunk.text,
                    }
                    for c in result.chunks
                ],
            },
        },
    )
    return True, f"Ingestion completed: {result.chunk_count} chunks."


class ExecutionCommandConsumer:
    """Pika consumer (blocking, runs in a daemon thread)."""

    def __init__(
        self,
        settings: Settings,
        runner: ExecutionRunner,
        loop: asyncio.AbstractEventLoop,
    ) -> None:
        self._settings = settings
        self._runner = runner
        self._loop = loop
        self._thread: threading.Thread | None = None
        self._stop = threading.Event()

    def start_in_thread(self) -> threading.Thread:
        """Start consuming in a daemon thread (non-blocking for the caller)."""
        thread = threading.Thread(
            target=self._consume_forever, name="nexus-ai-commands", daemon=True
        )
        thread.start()
        self._thread = thread
        return thread

    def _consume_forever(self) -> None:

        while not self._stop.is_set():
            try:
                self._consume_once()
            except Exception as exc:  # noqa: BLE001 — broker down: log, wait, retry.
                logger.error("command_consumer_error", error=str(exc))
                self._stop.wait(5)
            if not self._settings.rabbitmq_enabled:
                break

    def _consume_once(self) -> None:
        import pika

        credentials = pika.PlainCredentials(
            self._settings.rabbitmq_username, self._settings.rabbitmq_password
        )
        parameters = pika.ConnectionParameters(
            host=self._settings.rabbitmq_host,
            port=self._settings.rabbitmq_port,
            credentials=credentials,
            heartbeat=30,
        )
        connection = pika.BlockingConnection(parameters)
        try:
            channel = connection.channel()
            channel.exchange_declare(
                exchange=COMMANDS_EXCHANGE, exchange_type="topic", durable=True
            )
            channel.queue_declare(queue=COMMANDS_QUEUE, durable=True)
            for key in COMMAND_ROUTING_KEYS:
                channel.queue_bind(
                    exchange=COMMANDS_EXCHANGE, queue=COMMANDS_QUEUE, routing_key=key
                )
            channel.basic_qos(prefetch_count=1)

            def on_message(ch, method, _properties, body):  # type: ignore[no-untyped-def]
                try:
                    command = json.loads(body.decode("utf-8"))
                except (ValueError, UnicodeDecodeError):
                    ch.basic_reject(delivery_tag=method.delivery_tag, requeue=False)
                    return
                future = asyncio.run_coroutine_threadsafe(
                    handle_command(command, self._runner), self._loop
                )
                try:
                    handled, _ = future.result(timeout=30)
                except Exception:  # noqa: BLE001 — dispatch failure: requeue once via nack.
                    ch.basic_nack(delivery_tag=method.delivery_tag, requeue=True)
                    return
                if handled:
                    ch.basic_ack(delivery_tag=method.delivery_tag)
                else:
                    ch.basic_reject(delivery_tag=method.delivery_tag, requeue=False)

            channel.basic_consume(
                queue=COMMANDS_QUEUE, on_message_callback=on_message
            )
            channel.start_consuming()
        finally:
            try:
                connection.close()
            except Exception:  # noqa: BLE001, S110 — closing a dead connection is best-effort.
                pass


class IngestionCommandConsumer:
    """Pika consumer (blocking, daemon thread) — nexus.ai.ingestion-commands.

    Consumes ``document.ingest`` only (prefetch 1). ``pipeline_factory``
    builds an :class:`app.rag.ingestion.IngestionPipeline` from the
    command data (chunking settings); the publisher emits the completed /
    failed events. Malformed messages are rejected without requeue.
    """

    def __init__(self, settings: Settings, pipeline_factory, publisher, loop) -> None:
        self._settings = settings
        self._pipeline_factory = pipeline_factory
        self._publisher = publisher
        self._loop = loop
        self._thread: threading.Thread | None = None
        self._stop = threading.Event()

    def start_in_thread(self) -> threading.Thread:
        thread = threading.Thread(
            target=self._consume_forever, name="nexus-ai-ingestion", daemon=True
        )
        thread.start()
        self._thread = thread
        return thread

    def _consume_forever(self) -> None:
        while not self._stop.is_set():
            try:
                self._consume_once()
            except Exception as exc:  # noqa: BLE001 — broker down: log, wait, retry.
                logger.error("ingestion_consumer_error", error=str(exc))
                self._stop.wait(5)
            if not self._settings.rabbitmq_enabled:
                break

    def _consume_once(self) -> None:
        import pika

        credentials = pika.PlainCredentials(
            self._settings.rabbitmq_username, self._settings.rabbitmq_password
        )
        parameters = pika.ConnectionParameters(
            host=self._settings.rabbitmq_host,
            port=self._settings.rabbitmq_port,
            credentials=credentials,
            heartbeat=30,
        )
        connection = pika.BlockingConnection(parameters)
        try:
            channel = connection.channel()
            channel.exchange_declare(
                exchange=COMMANDS_EXCHANGE, exchange_type="topic", durable=True
            )
            channel.queue_declare(queue=INGESTION_QUEUE, durable=True)
            for key in INGESTION_ROUTING_KEYS:
                channel.queue_bind(
                    exchange=COMMANDS_EXCHANGE, queue=INGESTION_QUEUE, routing_key=key
                )
            channel.basic_qos(prefetch_count=1)

            def on_message(ch, method, _properties, body):  # type: ignore[no-untyped-def]
                try:
                    command = json.loads(body.decode("utf-8"))
                except (ValueError, UnicodeDecodeError):
                    ch.basic_reject(delivery_tag=method.delivery_tag, requeue=False)
                    return
                future = asyncio.run_coroutine_threadsafe(
                    handle_ingest_command(command, self._pipeline_factory, self._publisher),
                    self._loop,
                )
                try:
                    handled, _ = future.result(timeout=300)
                except Exception:  # noqa: BLE001 — dispatch failure: requeue once.
                    ch.basic_nack(delivery_tag=method.delivery_tag, requeue=True)
                    return
                if handled:
                    ch.basic_ack(delivery_tag=method.delivery_tag)
                else:
                    ch.basic_reject(delivery_tag=method.delivery_tag, requeue=False)

            channel.basic_consume(queue=INGESTION_QUEUE, on_message_callback=on_message)
            channel.start_consuming()
        finally:
            try:
                connection.close()
            except Exception:  # noqa: BLE001, S110 — best-effort close.
                pass
