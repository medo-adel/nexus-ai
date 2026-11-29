"""Execution traces for evaluation (structured, inspectable).

A trace is the per-execution record the eval harness scores: which
agents ran, in which order, which tools they called, token usage, and
any injection flags or errors. Traces are kept in memory and can be
appended to a JSONL file for later analysis. They never contain
secrets (tool arguments are recorded redacted by the executor).
"""

from __future__ import annotations

import os
from datetime import datetime, timezone

from pydantic import BaseModel, Field


class TraceEvent(BaseModel):
    """One trace event inside an execution trace."""

    execution_id: str
    event: str
    agent_type: str = ""
    detail: dict = Field(default_factory=dict)
    timestamp: str = ""


class TraceRecorder:
    """Collects trace events for executions (in-memory + optional JSONL)."""

    def __init__(self, jsonl_path: str | None = None) -> None:
        self._events: list[TraceEvent] = []
        self._jsonl_path = jsonl_path

    def record(
        self, execution_id: str, event: str, agent_type: str = "", detail: dict | None = None
    ) -> TraceEvent:
        trace = TraceEvent(
            execution_id=execution_id,
            event=event,
            agent_type=agent_type,
            detail=detail or {},
            timestamp=datetime.now(timezone.utc).isoformat(),
        )
        self._events.append(trace)
        if self._jsonl_path:
            os.makedirs(os.path.dirname(os.path.abspath(self._jsonl_path)), exist_ok=True)
            with open(self._jsonl_path, "a", encoding="utf-8") as handle:
                handle.write(trace.model_dump_json() + "\n")
        return trace

    def events_for(self, execution_id: str) -> list[TraceEvent]:
        return [e for e in self._events if e.execution_id == execution_id]

    def agent_sequence(self, execution_id: str) -> list[str]:
        """Agent types in run order (from step-completed events)."""
        return [
            e.agent_type
            for e in self.events_for(execution_id)
            if e.event == "step_completed" and e.agent_type
        ]
