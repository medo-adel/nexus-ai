"""Short-term working memory (Phase 5) — one execution's scratchpad.

Lives only for the duration of an execution: the agent's working
notes, intermediate findings, and the current sub-question list.
Bounded (``max_items``) and keyed by execution id; it is never
persisted and never shared across organizations — a new execution
starts with an empty scratchpad.
"""

from __future__ import annotations

from collections import OrderedDict


class WorkingMemory:
    """Bounded per-execution scratchpad."""

    def __init__(self, execution_id: str, organization_id: str, max_items: int = 50) -> None:
        self.execution_id = execution_id
        self.organization_id = organization_id
        self.max_items = max(1, max_items)
        self._items: OrderedDict[str, str] = OrderedDict()

    def put(self, key: str, value: str) -> None:
        self._items[key] = value
        self._items.move_to_end(key)
        while len(self._items) > self.max_items:
            self._items.popitem(last=False)

    def get(self, key: str, default: str | None = None) -> str | None:
        return self._items.get(key, default)

    def items(self) -> dict[str, str]:
        return dict(self._items)

    def __len__(self) -> int:
        return len(self._items)
