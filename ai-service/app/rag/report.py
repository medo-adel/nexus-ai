"""Report generation (Phase 5) — structured report from a Q&A session.

Used by the Documentation agent (and the Analyst agent for its
summary view) when a knowledge question has been answered. The report
is data, not prose invented by the model: question, grounded answer,
citations (each resolving to a real in-org chunk of the current
version), and the sources used. When the answer is a not-found, the
report says so — it never presents an empty citation list as a
complete answer.
"""

from __future__ import annotations

from dataclasses import dataclass, field

from app.rag.citations import Citation
from app.rag.grounding import GroundedAnswer


@dataclass
class Report:
    """Structured Q&A report (contract §10.5 answer object + sources)."""

    question: str
    answer: str
    language: str
    citations: list[Citation] = field(default_factory=list)
    sources_used: list[str] = field(default_factory=list)
    execution_id: str = ""
    found: bool = False

    def to_dict(self) -> dict:
        return {
            "question": self.question,
            "answer": self.answer,
            "language": self.language,
            "citations": [c.to_dict() for c in self.citations],
            "sourcesUsed": self.sources_used,
            "executionId": self.execution_id,
            "found": self.found,
        }


def build_report(
    question: str, grounded: GroundedAnswer, execution_id: str = ""
) -> Report:
    """Build a report from a grounded answer."""
    return Report(
        question=question,
        answer=grounded.answer,
        language=grounded.language,
        citations=list(grounded.citations),
        sources_used=list(grounded.sources_used),
        execution_id=execution_id,
        found=grounded.found,
    )
