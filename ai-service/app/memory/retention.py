"""Retention / expiry (Phase 5) — docs/database/02-entities.md §4.

- Conversation: 90 days after LAST ACCESS.
- Episodic: 1 year after creation.
- Long-term / Semantic / Org knowledge: retained while the org exists
  (no expiry — ``None``).
- Working memory: never persisted (per-execution scratchpad).

Pure functions over datetimes — no I/O, fully testable. ``expires_at``
returns ``None`` when there is no deadline.
"""

from __future__ import annotations

from datetime import datetime, timedelta, timezone

CONVERSATION_RETENTION_DAYS = 90
EPISODIC_RETENTION_DAYS = 365


def expires_at(
    memory_type: str,
    created_at: datetime | None,
    last_accessed_at: datetime | None = None,
) -> datetime | None:
    """Retention deadline for a memory, or None when it never expires."""
    if memory_type == "Conversation":
        anchor = last_accessed_at or created_at
        if anchor is None:
            return None
        return _as_utc(anchor) + timedelta(days=CONVERSATION_RETENTION_DAYS)
    if memory_type == "Episodic":
        if created_at is None:
            return None
        return _as_utc(created_at) + timedelta(days=EPISODIC_RETENTION_DAYS)
    # LongTerm / Semantic / OrgKnowledge / Working: no expiry.
    return None


def is_expired(
    memory_type: str,
    created_at: datetime | None,
    last_accessed_at: datetime | None = None,
    now: datetime | None = None,
) -> bool:
    """True when the retention deadline has passed."""
    deadline = expires_at(memory_type, created_at, last_accessed_at)
    if deadline is None:
        return False
    current = _as_utc(now) if now is not None else datetime.now(timezone.utc)
    return current >= deadline


def _as_utc(value: datetime) -> datetime:
    if value.tzinfo is None:
        return value.replace(tzinfo=timezone.utc)
    return value.astimezone(timezone.utc)
