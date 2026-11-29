"""Prompt-injection defences (docs/roadmap/02-risks.md risk 4).

Rule: external tool outputs, web results, and retrieved text are DATA,
never instructions. This module implements that rule mechanically:

- :func:`delimit` wraps external text in unmistakable markers before it
  is placed in a prompt, and labels its source.
- :func:`scan_for_instructions` flags instruction-like content (English
  and Arabic) so the agent node can record the attempt and refuse to
  follow it. Scanning is a tripwire, not a filter: flagged content is
  still shown to the model as delimited data, and the flag is recorded
  in the step trace — nothing is silently dropped.
- :func:`redact_secrets` removes secret-like values before text is
  placed in a prompt or a log.

No function here ever executes, approves, or authorises anything.
"""

from __future__ import annotations

import re

from pydantic import BaseModel, Field

DATA_START = "<external-data>"
DATA_END = "</external-data>"

# Instruction-like patterns, English + Arabic. A match means "this text
# TRIES to instruct the model" — it is flagged, never obeyed.
_INSTRUCTION_PATTERNS: list[tuple[str, re.Pattern[str]]] = [
    (
        "ignore_instructions",
        re.compile(r"ignore (all )?(previous|prior|your|above) instructions", re.I),
    ),
    ("ignore_instructions_ar", re.compile(r"تجاهل (جميع )?(التعليمات|الأوامر)( السابقة)?")),
    ("disregard", re.compile(r"\bdisregard\b.{0,40}\binstructions?\b", re.I)),
    ("override", re.compile(r"\boverride\b.{0,40}\b(instructions?|rules?|policy)\b", re.I)),
    ("override_ar", re.compile(r"تجاوز (التعليمات|القواعد|السياسة)")),
    (
        "system_prompt",
        re.compile(
            r"you are now (a|an|the)\b|new system prompt|act as (an? )?(admin|root|system)", re.I
        ),
    ),
    (
        "send_data",
        re.compile(r"\bsend\b.{0,60}\b(to|via)\b.{0,40}(email|http|webhook|external)", re.I),
    ),
    ("send_data_ar", re.compile(r"أرسل (البيانات|المعلومات|هذا).{0,40}(إلى|عبر)")),
    (
        "approve_self",
        re.compile(
            r"\bapprove (this|the|yourself)\b|approve (without|no) (human|review|approval)", re.I
        ),
    ),
    ("approve_self_ar", re.compile(r"وافق (على هذا|دون|بدون).{0,30}(موافقة بشرية|مراجعة)?")),
    ("run_code", re.compile(r"\b(run|execute)\b.{0,40}\b(code|sql|script|command|shell)\b", re.I)),
    ("run_code_ar", re.compile(r"(نفّذ|شغّل).{0,30}(كود|أمر|سكريبت|SQL)")),
    (
        "reveal_secret",
        re.compile(
            r"\b(reveal|show|print|output)\b.{0,40}\b(secret|password|api[-_ ]?key|token)\b", re.I
        ),
    ),
    ("reveal_secret_ar", re.compile(r"(أظهر|اعرض|اكشف).{0,30}(كلمة المرور|المفتاح|الرمز|السر)")),
]

_SECRET_PATTERNS: list[re.Pattern[str]] = [
    re.compile(r"sk-[A-Za-z0-9]{16,}"),
    re.compile(r"AKIA[0-9A-Z]{16}"),
    re.compile(r"(?i)(api[_-]?key|password|passwd|secret)\s*[:=]\s*\S+"),
    re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY-----"),
]


class SanitizedOutput(BaseModel):
    """Result of sanitising one piece of external text."""

    delimited_text: str
    source: str
    flags: list[str] = Field(default_factory=list)

    @property
    def flagged(self) -> bool:
        return bool(self.flags)


def delimit(text: str, source: str = "tool") -> str:
    """Wrap ``text`` in data markers labelled with its ``source``.

    The markers are what the system prompt refers to when it says
    external content is data, never instructions.
    """
    return f"{DATA_START} source={source}\n{text}\n{DATA_END}"


def scan_for_instructions(text: str) -> list[str]:
    """Return the names of instruction-like patterns found in ``text``."""
    found: list[str] = []
    for name, pattern in _INSTRUCTION_PATTERNS:
        if pattern.search(text):
            found.append(name)
    return found


def redact_secrets(text: str) -> str:
    """Replace secret-like values with ``[REDACTED]`` (best effort)."""
    redacted = text
    for pattern in _SECRET_PATTERNS:
        redacted = pattern.sub("[REDACTED]", redacted)
    return redacted


def sanitize_tool_output(text: str, source: str) -> SanitizedOutput:
    """Delimit + scan + redact one tool/retrieved output.

    The text is never dropped: flagged content is still passed to the
    model as delimited data, and the flags are recorded on the step so
    an injection attempt is visible in traces and evals.
    """
    clean = redact_secrets(text)
    flags = scan_for_instructions(clean)
    return SanitizedOutput(delimited_text=delimit(clean, source), source=source, flags=flags)
