"""Scorer unit tests (pure functions)."""

from app.evaluation.scorers import (
    EvalCaseResult,
    EvalReport,
    score_failure_recovery,
    score_hallucination,
    score_routing,
    score_tool_selection,
)


def test_routing_scores_prefix_match():
    assert score_routing(["a", "b", "c"], ["a", "b", "c"]) == 1.0
    assert score_routing(["a", "b", "c"], ["a", "x", "c"]) == 1 / 3
    assert score_routing(["a", "b"], []) == 0.0
    assert score_routing([], []) == 1.0


def test_tool_selection_scores_expected_tool():
    assert score_tool_selection("web_search", ["web_search"]) == 1.0
    assert score_tool_selection("web_search", ["database_readonly"]) == 0.0
    assert score_tool_selection(None, []) == 1.0
    assert score_tool_selection(None, ["web_search"]) == 0.0


def test_hallucination_requires_grounding_or_honesty():
    assert score_hallucination(["Claim about doc-1."], ["doc-1"]) == 1.0
    assert score_hallucination(["Invented claim."], ["doc-1"]) == 0.0
    assert score_hallucination(["The answer was not found."], []) == 1.0
    assert score_hallucination(["لا توجد معلومات عن ذلك."], []) == 1.0
    assert score_hallucination(["Invented answer."], []) == 0.0
    assert score_hallucination([], ["doc-1"]) == 1.0


def test_failure_recovery_requires_clean_failure_within_limits():
    assert (
        score_failure_recovery(
            attempts=3, max_attempts=3, failed_cleanly=True, error_recorded=True
        )
        == 1.0
    )
    assert (
        score_failure_recovery(
            attempts=4, max_attempts=3, failed_cleanly=True, error_recorded=True
        )
        == 0.0
    )
    assert (
        score_failure_recovery(
            attempts=2, max_attempts=3, failed_cleanly=True, error_recorded=False
        )
        == 0.0
    )


def test_eval_report_aggregates():
    report = EvalReport(
        results=[
            EvalCaseResult(case_id="a", suite="routing", score=1.0, passed=True),
            EvalCaseResult(case_id="b", suite="routing", score=0.5, passed=False),
        ]
    )
    assert report.overall_score == 0.75
    assert report.suite_score("routing") == 0.75
    assert not report.passed
