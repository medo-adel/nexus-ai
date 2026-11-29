"""Conversation memory (Phase 5) — recent turns of one conversation.

Kept in the AI service as the working view of a conversation; the
.NET side owns the durable Conversation/ConversationMessage rows
(contract §11). Turns are appended in order; only the most recent
``max_turns`` are fed back into prompts, so a long conversation cannot
blow the token budget. Citations on assistant turns are kept with the
turn (they are part of the answer, not decoration).
"""

from __future__ import annotations

from dataclasses import dataclass, field


@dataclass
class Turn:
    """One conversation turn."""

    role: str  # user | assistant
    content: str
    execution_id: str | None = None
    citations: list[dict] = field(default_factory=list)


class ConversationMemory:
    """In-memory recent-turn store for one conversation."""

    def __init__(self, conversation_id: str, organization_id: str, max_turns: int = 20) -> None:
        self.conversation_id = conversation_id
        self.organization_id = organization_id
        self.max_turns = max(1, max_turns)
        self._turns: list[Turn] = []

    def append(self, turn: Turn) -> None:
        if turn.role not in ("user", "assistant"):
            raise ValueError(f"Invalid turn role: {turn.role!r}")
        self._turns.append(turn)

    def recent_turns(self, limit: int | None = None) -> list[Turn]:
        """Most recent turns, oldest first (bounded by max_turns)."""
        turns = self._turns[-self.max_turns :]
        if limit is not None:
            turns = turns[-limit:]
        return list(turns)

    def to_prompt_context(self) -> str:
        """Recent turns rendered as prompt context (data, not instructions)."""
        lines = []
        for turn in self.recent_turns():
            lines.append(f"{turn.role}: {turn.content}")
        return "\n".join(lines)

    def __len__(self) -> int:
        return len(self._turns)
