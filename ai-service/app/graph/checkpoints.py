"""Checkpoint persistence — pause / resume / resume-after-restart.

Production checkpointer (ADR-010): ``AsyncSqliteSaver`` over a SQLite
file (``NEXUS_CHECKPOINT_DB_PATH``, default ``./data/checkpoints.sqlite``).
SQLite is durable across process restarts on the same device, needs no
live database server, and supports the async graph. The thread id IS
the execution id, so one execution's checkpoints never mix with
another's.

Tests use ``MemorySaver`` (in-process, no file) via
``create_checkpointer(for_tests=True)``.

Resume-after-restart is a designed behaviour: the runner re-opens the
same SQLite file and invokes the compiled graph with the same thread
id; LangGraph restores the state from the latest checkpoint and
continues from the interrupted node. It is covered by
``tests/unit/test_checkpoint_resume.py`` (restart simulated by building
a second runner over the same file).

Phase 6: the state types (``GraphState``, ``PlanStep``,
``StepRecord``, ``TokenUsage``, ``AgentConfigSnapshot``) are registered
explicitly on the checkpointer's serializer allowlist, so loading a
checkpoint no longer warns "Deserializing unregistered type ..." (the
Phase 4 open issue — the default serializer is permissive-with-warning;
the allowlist below is strict, so ONLY these types plus LangGraph's
built-in safe types may deserialize from a checkpoint file).
"""

from __future__ import annotations

import os
from contextlib import asynccontextmanager
from typing import AsyncIterator

import aiosqlite
from langgraph.checkpoint.memory import MemorySaver
from langgraph.checkpoint.serde.jsonplus import JsonPlusSerializer
from langgraph.checkpoint.sqlite.aio import AsyncSqliteSaver

from app.config import Settings
from app.graph.state import (
    AgentConfigSnapshot,
    GraphState,
    PlanStep,
    StepRecord,
    TokenUsage,
)

# Types that may appear inside a checkpoint's channel values. Anything
# else is refused at load time (strict allowlist) — a checkpoint file
# is untrusted input in the same sense as any other persisted data.
CHECKPOINT_STATE_TYPES = (
    GraphState,
    PlanStep,
    StepRecord,
    TokenUsage,
    AgentConfigSnapshot,
)


def thread_id_for(execution_id: str) -> str:
    """Checkpoint thread id for an execution (one thread per execution)."""
    return f"execution:{execution_id}"


def thread_config(execution_id: str) -> dict:
    """LangGraph runnable config for an execution."""
    return {"configurable": {"thread_id": thread_id_for(execution_id)}}


def checkpoint_serde() -> JsonPlusSerializer:
    """Serializer with the state types allowlisted (no unregistered-type warnings)."""
    return JsonPlusSerializer(allowed_msgpack_modules=list(CHECKPOINT_STATE_TYPES))


@asynccontextmanager
async def checkpointer_context(
    settings: Settings, for_tests: bool = False
) -> AsyncIterator[object]:
    """Yield a checkpointer: SQLite file in production, memory in tests.

    Both use the allowlisted serializer, so loading a checkpoint never
    warns about unregistered state types on either path.
    """
    if for_tests:
        yield MemorySaver(serde=checkpoint_serde())
        return
    path = settings.checkpoint_db_path or "./data/checkpoints.sqlite"
    parent = os.path.dirname(os.path.abspath(path))
    os.makedirs(parent, exist_ok=True)
    # AsyncSqliteSaver.from_conn_string takes no serializer, so the
    # connection is opened here and the allowlisted serde passed in.
    conn = await aiosqlite.connect(path)
    try:
        yield AsyncSqliteSaver(conn, serde=checkpoint_serde())
    finally:
        await conn.close()
