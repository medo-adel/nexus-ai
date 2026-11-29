"""Event publisher — nexus.events (docs/api/02-messaging-contracts.md §3.1).

Envelope (every event): ``eventId``, ``eventType`` (= routing key),
``version: 1``, ``timestamp``, ``organizationId``, ``executionId``,
``userId``, ``correlationId``, ``data``. No secrets in payloads.

Two implementations: :class:`InMemoryEventPublisher` (tests + the
no-broker fallback) and :class:`RabbitMQEventPublisher` (pika, durable
topic exchange ``nexus.events``, persistent delivery). A publish
failure is raised to the caller — the runner logs it and continues;
the .NET side remains the system of record, so a lost event is a
visibility gap, not lost work (recorded as an open issue in the
Phase 4 handover).
"""

from __future__ import annotations

import asyncio
import json
import uuid
from datetime import datetime, timezone
from typing import Protocol

import structlog

from app.config import Settings

logger = structlog.get_logger("nexus-ai-service.messaging")

EVENTS_EXCHANGE = "nexus.events"


def build_envelope(
    event_type: str,
    *,
    organization_id: str,
    execution_id: str | None,
    user_id: str | None,
    correlation_id: str,
    data: dict,
) -> dict:
    """Build the §3.1 event envelope for ``event_type``."""
    return {
        "eventId": str(uuid.uuid4()),
        "eventType": event_type,
        "version": 1,
        "timestamp": datetime.now(timezone.utc).isoformat(),
        "organizationId": organization_id,
        "executionId": execution_id,
        "userId": user_id,
        "correlationId": correlation_id,
        "actorId": "system",
        "actorType": "system",
        "data": data,
    }


class EventPublisher(Protocol):
    """Publishes execution/approval events (RabbitMQ or in-memory)."""

    async def publish(self, event_type: str, envelope_fields: dict) -> None: ...


class InMemoryEventPublisher:
    """Records published events in a list (tests; no broker needed)."""

    def __init__(self) -> None:
        self.events: list[dict] = []

    async def publish(self, event_type: str, envelope_fields: dict) -> None:
        envelope = build_envelope(
            event_type,
            organization_id=envelope_fields.get("organizationId", ""),
            execution_id=envelope_fields.get("executionId"),
            user_id=envelope_fields.get("userId"),
            correlation_id=envelope_fields.get("correlationId") or str(uuid.uuid4()),
            data=envelope_fields.get("data", {}),
        )
        self.events.append(envelope)

    def events_of_type(self, event_type: str) -> list[dict]:
        return [e for e in self.events if e["eventType"] == event_type]


class RabbitMQEventPublisher:
    """Publishes to ``nexus.events`` (topic, durable) via pika.

    Connection is lazy (first publish) so a missing broker does not
    crash startup; each publish opens a short-lived connection in a
    worker thread (pika is blocking). Publish failures raise
    so the caller can log them.
    """

    def __init__(self, settings: Settings) -> None:
        self._settings = settings

    def _publish_sync(self, event_type: str, envelope: dict) -> None:
        import pika

        credentials = pika.PlainCredentials(
            self._settings.rabbitmq_username, self._settings.rabbitmq_password
        )
        parameters = pika.ConnectionParameters(
            host=self._settings.rabbitmq_host,
            port=self._settings.rabbitmq_port,
            credentials=credentials,
            heartbeat=30,
            blocked_connection_timeout=10,
        )
        connection = pika.BlockingConnection(parameters)
        try:
            channel = connection.channel()
            channel.exchange_declare(
                exchange=EVENTS_EXCHANGE, exchange_type="topic", durable=True
            )
            properties = pika.BasicProperties(
                delivery_mode=2,  # persistent
                content_type="application/json",
                message_id=envelope["eventId"],
                correlation_id=envelope["correlationId"],
            )
            channel.basic_publish(
                exchange=EVENTS_EXCHANGE,
                routing_key=event_type,
                body=json.dumps(envelope).encode("utf-8"),
                properties=properties,
            )
        finally:
            connection.close()

    async def publish(self, event_type: str, envelope_fields: dict) -> None:
        envelope = build_envelope(
            event_type,
            organization_id=envelope_fields.get("organizationId", ""),
            execution_id=envelope_fields.get("executionId"),
            user_id=envelope_fields.get("userId"),
            correlation_id=envelope_fields.get("correlationId") or str(uuid.uuid4()),
            data=envelope_fields.get("data", {}),
        )
        try:
            await asyncio.to_thread(self._publish_sync, event_type, envelope)
        except Exception as exc:  # noqa: BLE001 — log + re-raise so the runner records it.
            logger.error(
                "event_publish_failed",
                event_type=event_type,
                error=str(exc),
            )
            raise
