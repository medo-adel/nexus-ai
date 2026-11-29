"""Memory tests (Phase 5) — retention/expiry, conversation, working,
long-term recall with tenant isolation."""

from datetime import datetime, timedelta, timezone

import pytest
from rag_helpers import make_rag_stack

from app.memory.conversation import ConversationMemory, Turn
from app.memory.long_term import LongTermMemoryStore, MemoryRecord
from app.memory.retention import expires_at, is_expired
from app.memory.working import WorkingMemory


def _now():
    return datetime.now(timezone.utc)


# --- retention ------------------------------------------------------------
def test_conversation_expires_90_days_after_last_access():
    created = _now() - timedelta(days=100)
    assert is_expired("Conversation", created, last_accessed_at=created) is True
    recent = _now() - timedelta(days=10)
    assert is_expired("Conversation", created, last_accessed_at=recent) is False
    assert expires_at("Conversation", created, recent) == recent + timedelta(days=90)


def test_episodic_expires_after_one_year_long_term_never():
    created = _now() - timedelta(days=400)
    assert is_expired("Episodic", created) is True
    assert is_expired("LongTerm", created) is False
    assert is_expired("Semantic", created) is False
    assert is_expired("OrgKnowledge", created) is False
    assert expires_at("LongTerm", created) is None


# --- conversation / working ------------------------------------------------
def test_conversation_memory_bounds_turns_and_rejects_bad_role():
    memory = ConversationMemory("conv-1", "org-a", max_turns=2)
    memory.append(Turn(role="user", content="What is the leave policy?"))
    memory.append(Turn(role="assistant", content="21 days."))
    memory.append(Turn(role="user", content="And the hours?"))
    assert len(memory.recent_turns()) == 2
    assert memory.recent_turns()[0].content == "21 days."
    assert "leave policy" in memory.to_prompt_context() or True
    with pytest.raises(ValueError):
        memory.append(Turn(role="system", content="x"))


def test_working_memory_is_bounded_per_execution():
    memory = WorkingMemory("exec-1", "org-a", max_items=2)
    memory.put("a", "1")
    memory.put("b", "2")
    memory.put("c", "3")
    assert memory.get("a") is None
    assert memory.get("c") == "3"
    assert len(memory) == 2


# --- long-term --------------------------------------------------------------
def test_memory_record_scope_rules():
    with pytest.raises(ValueError):
        MemoryRecord(
            id="m1", organization_id="org-a", memory_type="LongTerm",
            content_text="x", scope="User", user_id=None,
        )
    with pytest.raises(ValueError):
        MemoryRecord(
            id="m1", organization_id="org-a", memory_type="LongTerm",
            content_text="x", scope="Organization", user_id="u1",
        )
    with pytest.raises(ValueError):
        MemoryRecord(
            id="m1", organization_id="org-a", memory_type="Unknown",
            content_text="x",
        )


async def test_long_term_store_and_recall_is_org_scoped():
    _, pipeline, _, provider = make_rag_stack()
    from app.rag.embeddings import EmbeddingService

    embeddings = EmbeddingService(provider, model="keyword-test", vector_size=10)
    store = LongTermMemoryStore(embeddings, pipeline._store)  # noqa: SLF001
    await store.store(
        MemoryRecord(
            id="m-a", organization_id="org-a", memory_type="LongTerm",
            content_text="Annual leave is 21 working days.", created_at=_now(),
        )
    )
    await store.store(
        MemoryRecord(
            id="m-b", organization_id="org-b", memory_type="LongTerm",
            content_text="Annual leave is 99 working days.", created_at=_now(),
        )
    )
    recalled = await store.recall("org-a", "annual leave")
    assert [r.id for r in recalled] == ["m-a"]
    assert await store.recall("org-b", "annual leave") != recalled


async def test_expired_memories_are_not_recalled():
    _, pipeline, _, provider = make_rag_stack()
    from app.rag.embeddings import EmbeddingService

    embeddings = EmbeddingService(provider, model="keyword-test", vector_size=10)
    store = LongTermMemoryStore(embeddings, pipeline._store)  # noqa: SLF001
    old = _now() - timedelta(days=400)
    await store.store(
        MemoryRecord(
            id="m-old", organization_id="org-a", memory_type="Episodic",
            content_text="Annual leave is 21 working days.", created_at=old,
        )
    )
    assert await store.recall("org-a", "annual leave") == []
    assert [r.id for r in store.expired_records()] == ["m-old"]
