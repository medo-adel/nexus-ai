"""Memory package (Phase 5) — conversation, working, long-term, retention.

Tenant isolation: every memory record carries ``organization_id`` and,
for user-scope memories, ``user_id``. Vector points live in the
``memories`` Qdrant collection with the same mandatory org filter as
knowledge (see ``app/rag/vector_store.py``). Retention is in
``retention.py`` (entities §4): conversation 90 days after last
access, episodic 1 year, long-term / semantic / org knowledge while
the org exists.
"""

from __future__ import annotations
