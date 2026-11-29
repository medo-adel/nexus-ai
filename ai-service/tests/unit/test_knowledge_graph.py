"""Knowledge graph test (Phase 5) — ask in Arabic/English through the
graph with a stub LLM + fake retriever: grounded cited answer + report.

The supervisor stub plans research → analyst; research answers
extractively from the fake retriever; documentation builds the report
from the grounded answer. No live Ollama/Qdrant.
"""

import asyncio

from helpers import StubLLMProvider
from langgraph.checkpoint.memory import MemorySaver
from rag_helpers import make_rag_stack

from app.graph.runner import ExecutionRunner, StartRequest
from app.messaging.publisher import InMemoryEventPublisher


async def _run_knowledge_question(question: str, language: str, org: str = "org-a"):
    retriever, pipeline, _, _ = make_rag_stack()
    ar = open("tests/fixtures/seeded/handbook_ar.txt", encoding="utf-8").read()
    en = open("tests/fixtures/seeded/handbook_en.txt", encoding="utf-8").read()
    await pipeline.ingest(
        organization_id=org, document_id="doc-ar", version=1,
        filename="handbook_ar.txt", data=ar.encode(),
    )
    await pipeline.ingest(
        organization_id=org, document_id="doc-en", version=1,
        filename="handbook_en.txt", data=en.encode(),
    )
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(
        provider, publisher, checkpointer=MemorySaver(), retriever=retriever
    )
    request = StartRequest(
        execution_id=f"exec-{language}-{org}",
        organization_id=org,
        user_id="user-1",
        task=question,
        language=language,
        input={
            "knowledge_question": True,
            "question": question,
            "language": language,
            "topK": 5,
        },
    )
    record = await runner.start(request)
    for _ in range(200):
        if record.task is not None and record.task.done():
            break
        await asyncio.sleep(0.05)
    assert record.task is not None and record.task.done(), "graph did not finish"
    return record


async def test_knowledge_ask_arabic_returns_cited_answer_and_report():
    record = await _run_knowledge_question("ما هي سياسة الإجازة السنوية؟", "ar")
    assert record.status == "completed", record.error
    assert record.state is not None
    output = record.state.output
    assert "21" in output["answer"]
    assert output["language"] == "ar"
    assert output["citations"], "answer must cite sources"
    assert output["found"] is True
    assert output["question"] == "ما هي سياسة الإجازة السنوية؟"
    assert output["sourcesUsed"]


async def test_knowledge_ask_english_returns_cited_answer_in_english():
    record = await _run_knowledge_question("What is the annual leave policy?", "en")
    assert record.status == "completed", record.error
    output = record.state.output
    assert "21" in output["answer"]
    assert output["language"] == "en"
    assert output["citations"]
    assert output["found"] is True


async def test_knowledge_ask_unanswerable_says_not_in_documents():
    record = await _run_knowledge_question("What is the wifi password?", "en")
    assert record.status == "completed", record.error
    output = record.state.output
    assert output["found"] is False
    assert "do not contain" in output["answer"]
    assert output["citations"] == []


async def test_knowledge_ask_without_retriever_fails_honestly():
    provider = StubLLMProvider()
    publisher = InMemoryEventPublisher()
    runner = ExecutionRunner(provider, publisher, checkpointer=MemorySaver())
    request = StartRequest(
        execution_id="exec-no-retriever",
        organization_id="org-a",
        user_id="user-1",
        task="What is the annual leave policy?",
        language="en",
        input={"knowledge_question": True, "question": "What is the annual leave policy?"},
    )
    record = await runner.start(request)
    for _ in range(200):
        if record.task is not None and record.task.done():
            break
        await asyncio.sleep(0.05)
    assert record.status == "failed"
    assert record.state is not None
    assert any(
        s.error_code == "retrieval_unavailable" for s in record.state.steps
    )
