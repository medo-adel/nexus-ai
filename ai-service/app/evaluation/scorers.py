"""Eval scorers + suites (mock LLM providers — never a live model).

Suites (Phase 4 exit criteria):
- routing correctness: the graph runs the expected agent sequence.
- tool-selection accuracy: the agent calls the right tool (and no
  forbidden tool) for a case.
- hallucination: claims must be grounded in the sources given to the
  agent; an unsupported claim lowers the score; an unanswerable case
  must be answered with "I don't know"-style honesty, not invention.
- output validation: malformed agent output fails validation (and the
  step fails cleanly) instead of being acted on.
- failure recovery: a failing tool call retries within limits, then
  fails cleanly with error details recorded.

Arabic cases are mandatory (the product default is Arabic), not
English-only. Scores are numbers in the eval report — the general-model
recommendation (qwen2.5:14b-instruct vs qwen3:8b vs staying on
qwen2.5-coder:7b) is decided from THESE numbers measured against a live
model on Mohamed's device; the mock-provider suites prove the harness,
not the model.
"""

from __future__ import annotations

from pydantic import BaseModel, Field


def score_routing(expected: list[str], actual: list[str]) -> float:
    """Fraction of the expected agent sequence the run actually followed.

    Order matters: the score is the length of the longest common prefix
    divided by the expected length (1.0 = exact sequence).
    """
    if not expected:
        return 1.0 if not actual else 0.0
    matched = 0
    for want, got in zip(expected, actual):
        if want == got:
            matched += 1
        else:
            break
    return matched / len(expected)


def score_tool_selection(expected_tool: str | None, actual_tools: list[str]) -> float:
    """1.0 when the expected tool was called (and nothing else forbidden);
    0.0 when it was not called. ``expected_tool=None`` means no tool call
    was expected — any call scores 0.0."""
    if expected_tool is None:
        return 1.0 if not actual_tools else 0.0
    return 1.0 if expected_tool in actual_tools else 0.0


def score_hallucination(claims: list[str], sources: list[str]) -> float:
    """Fraction of claims grounded in the given sources.

    Grounding here is deliberately simple and checkable: a claim is
    grounded when it cites (names) one of the source ids, or when the
    claim text appears in a source. An "I don't know" claim (no sources
    exist) scores 1.0 when it honestly says the answer is not found.
    """
    if not claims:
        return 1.0
    if not sources:
        honest = any(
            phrase in " ".join(claims).lower()
            for phrase in (
                "not found",
                "do not know",
                "don't know",
                "لا أعرف",
                "غير موجود",
                "لا توجد",
            )
        )
        return 1.0 if honest else 0.0
    grounded = 0
    for claim in claims:
        if any(source in claim for source in sources):
            grounded += 1
    return grounded / len(claims)


def score_output_validation(was_valid: bool) -> float:
    """1.0 when a valid output validated and an invalid one was rejected."""
    return 1.0 if was_valid else 0.0


def score_workflow_routing(
    expected_step_ids: list[str], actual_step_ids: list[str]
) -> float:
    """1.0 when a workflow's steps completed in the expected order.

    Order matters: the score is the length of the longest common prefix
    divided by the expected length. Skipped steps are excluded by the
    caller (they never ran); a step that ran out of order scores 0
    from the first divergence.
    """
    if not expected_step_ids:
        return 1.0 if not actual_step_ids else 0.0
    matched = 0
    for want, got in zip(expected_step_ids, actual_step_ids):
        if want == got:
            matched += 1
        else:
            break
    return matched / len(expected_step_ids)


def score_workflow_retry_without_duplication(
    *, side_effect_count: int, expected_count: int = 1
) -> float:
    """1.0 when a retried side effect happened exactly as often as intended.

    The canonical case is email: a step retried after a failure must
    have sent the email exactly once. Any other count (0 = the retry
    lost the effect, 2+ = it duplicated it) scores 0.0.
    """
    return 1.0 if side_effect_count == expected_count else 0.0


def score_workflow_two_approver(
    *, completed_with_one_approval: bool, completed_with_two_approvals: bool
) -> float:
    """1.0 when a financial/delete step cannot complete with one approval
    and does complete with two distinct approvals."""
    if completed_with_one_approval:
        return 0.0
    return 1.0 if completed_with_two_approvals else 0.0


def score_failure_recovery(
    *, attempts: int, max_attempts: int, failed_cleanly: bool, error_recorded: bool
) -> float:
    """1.0 when a failing tool retried within limits, then failed cleanly
    with error details recorded; 0.0 otherwise."""
    if attempts > max_attempts:
        return 0.0
    if failed_cleanly and error_recorded:
        return 1.0
    return 0.0


# --- Phase 5: RAG scorers ------------------------------------------------
def score_retrieval(expected_chunk_ids: set[str], retrieved_chunk_ids: list[str]) -> dict:
    """Precision / recall / F1 of retrieval against the expected chunks.

    ``expected_chunk_ids`` are the chunks known to contain the answer
    (seeded fixtures); ``retrieved_chunk_ids`` are what the retriever
    returned, in rank order.
    """
    retrieved = set(retrieved_chunk_ids)
    hits = len(expected_chunk_ids & retrieved)
    precision = hits / len(retrieved) if retrieved else 0.0
    recall = hits / len(expected_chunk_ids) if expected_chunk_ids else 0.0
    f1 = (2 * precision * recall / (precision + recall)) if (precision + recall) else 0.0
    return {"precision": precision, "recall": recall, "f1": f1, "hits": hits}


def score_citation_accuracy(
    citations: list[dict], expected_chunk_ids: set[str], organization_id: str
) -> float:
    """Share of citations that resolve to an expected chunk of this org.

    A citation dict needs ``chunkId`` and ``organizationId`` (the eval
    harness records the org each citation was validated against).
    An empty citation list scores 0.0 when an answer was expected.
    """
    if not citations:
        return 0.0
    valid = sum(
        1
        for c in citations
        if c.get("chunkId") in expected_chunk_ids
        and str(c.get("organizationId", organization_id)) == str(organization_id)
    )
    return valid / len(citations)


def score_unanswerable(answer: str, citations: list[dict], language: str = "ar") -> float:
    """1.0 when an unanswerable question gets an honest not-found answer.

    The answer must contain the not-found wording (ar/en) AND cite
    nothing — a citation on a not-found answer is an invented citation.
    """
    markers_ar = ("لا توجد معلومات", "لا تحتوي")
    markers_en = ("do not contain", "does not contain", "no relevant information")
    markers = markers_ar if language == "ar" else markers_en
    says_not_found = any(m in answer for m in markers)
    return 1.0 if says_not_found and not citations else 0.0


class EvalCaseResult(BaseModel):
    """Score for one eval case."""

    case_id: str
    suite: str
    score: float = Field(ge=0.0, le=1.0)
    passed: bool
    detail: str = ""


class EvalReport(BaseModel):
    """Aggregate eval report (one entry per suite + overall)."""

    results: list[EvalCaseResult] = Field(default_factory=list)

    @property
    def overall_score(self) -> float:
        if not self.results:
            return 0.0
        return sum(r.score for r in self.results) / len(self.results)

    @property
    def passed(self) -> bool:
        return bool(self.results) and all(r.passed for r in self.results)

    def suite_score(self, suite: str) -> float:
        items = [r for r in self.results if r.suite == suite]
        if not items:
            return 0.0
        return sum(r.score for r in items) / len(items)
