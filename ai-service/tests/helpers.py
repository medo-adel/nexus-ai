"""Shared test doubles for Phase 4 tests (stub LLM, fake SMTP, stub DB).

No test in this file calls a live model, a live SMTP server, a live
database, or the network. The stub provider returns canned JSON per
agent (detected from the system prompt, which names the agent in Latin
in both languages).
"""

from __future__ import annotations

import json

from app.llm.provider import EmbeddingResult, LLMGenerateResult


def _agent_json(summary: str, findings: list[str], **extra: object) -> str:
    payload = {
        "summary": summary,
        "findings": findings,
        "tool_calls": [],
        "next_action": "done",
        "done": False,
    }
    payload.update(extra)
    return json.dumps(payload)


DEFAULT_RESPONSES: dict[str, str] = {
    "supervisor": _agent_json(
        "Plan created.",
        [
            "planning: Break the task into steps.",
            "research: Search the web for facts.",
            "analyst: Analyse the findings.",
        ],
        next_action="planning",
    ),
    "planning": _agent_json(
        "Steps defined.",
        ["Step 1: research.", "Step 2: analyse."],
        next_action="research",
    ),
    "research": _agent_json(
        "Found facts.",
        ["Fact one from source doc-1."],
        next_action="analyst",
    ),
    "developer": _agent_json(
        "Code change ready.",
        ["Changed one function."],
        next_action="done",
        done=True,
    ),
    "database": _agent_json(
        "Data read.",
        ["Row count is 3."],
        next_action="done",
        done=True,
    ),
    "testing": _agent_json(
        "All checks passed.",
        ["Check 1 passed."],
        next_action="done",
        done=True,
    ),
    "reviewer": _agent_json(
        "Review passed.",
        ["No issues found."],
        next_action="documentation",
    ),
    "documentation": _agent_json(
        "Report written.",
        ["Report ready."],
        next_action="done",
        done=True,
    ),
    "analyst": _agent_json(
        "Analysis done.",
        ["Finding A."],
        next_action="done",
        done=True,
    ),
}

AGENT_NAMES = (
    "supervisor",
    "planning",
    "research",
    "developer",
    "database",
    "testing",
    "reviewer",
    "documentation",
    "analyst",
)


class StubLLMProvider:
    """Mock LLM provider: canned JSON per agent, fixed token counts."""

    def __init__(self, responses: dict[str, str] | None = None) -> None:
        self.responses = dict(DEFAULT_RESPONSES)
        if responses:
            self.responses.update(responses)
        self.calls: list[dict] = []

    def _detect_agent(self, prompt: str) -> str:
        lowered = prompt.lower()
        for name in AGENT_NAMES:
            if f"وكيل {name}" in lowered or f"the {name} agent" in lowered:
                return name
        return "supervisor"

    async def generate(
        self, prompt: str, model: str | None = None, **kwargs: object
    ) -> LLMGenerateResult:
        agent = self._detect_agent(prompt)
        self.calls.append({"agent": agent, "model": model, "prompt": prompt})
        return LLMGenerateResult(
            text=self.responses[agent],
            model=model or "stub-model",
            prompt_tokens=10,
            completion_tokens=20,
            total_tokens=30,
        )

    async def embed(
        self, texts: list[str], model: str | None = None
    ) -> EmbeddingResult:
        return EmbeddingResult(embeddings=[[0.0] * 4 for _ in texts], model=model or "stub")


class FakeSMTP:
    """Fake SMTP client: records sent messages, never touches the network."""

    sent: list[dict] = []

    def __init__(self, host: str, port: int) -> None:
        self.host = host
        self.port = port

    def starttls(self) -> None:
        return None

    def login(self, username: str, password: str) -> None:
        return None

    def send_message(self, message) -> None:  # type: ignore[no-untyped-def]
        FakeSMTP.sent.append(
            {
                "from": message["From"],
                "to": message["To"],
                "subject": message["Subject"],
                "body": message.get_content(),
            }
        )

    def quit(self) -> None:
        return None


class StubDatabaseBackend:
    """Stub database backend: returns canned rows for allow-listed templates."""

    def __init__(self, rows: list[dict] | None = None) -> None:
        self.rows = rows if rows is not None else [{"Status": "Completed", "Count": 3}]
        self.calls: list[dict] = []

    def execute(self, template: str, sql: str, params: list[object]) -> list[dict]:
        self.calls.append({"template": template, "sql": sql, "params": params})
        return list(self.rows)
