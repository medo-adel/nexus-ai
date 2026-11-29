"""LLM output validation (Pydantic) — before any side-effecting tool call.

Every agent answer must parse as :class:`AgentOutput`. A malformed or
non-conforming answer is a step failure (after retries), never a silent
fallback and never a reason to guess what the model meant. Tool calls
inside the output are validated separately by
:func:`validate_tool_call` against the tool registry schema before the
executor runs them.
"""

from __future__ import annotations

import json
import re

from pydantic import BaseModel, Field, ValidationError

from app.tools.registry import TOOL_CATALOG


class OutputValidationError(ValueError):
    """Raised when an agent's raw output does not validate."""


class ToolCallRequest(BaseModel):
    """One tool call requested by an agent (validated before execution)."""

    tool: str
    arguments: dict = Field(default_factory=dict)


class AgentOutput(BaseModel):
    """The ONE JSON shape every agent must return (see app/llm/prompts.py)."""

    summary: str = Field(min_length=1, max_length=4000)
    findings: list[str] = Field(default_factory=list)
    tool_calls: list[ToolCallRequest] = Field(default_factory=list)
    next_action: str = ""
    done: bool = False


_FENCE_RE = re.compile(r"```(?:json)?\s*(.*?)\s*```", re.DOTALL | re.IGNORECASE)


def _extract_json(raw: str) -> str:
    """Pull the JSON object out of raw model text (fences tolerated)."""
    text = raw.strip()
    if not text:
        raise OutputValidationError("Agent returned empty output.")
    match = _FENCE_RE.search(text)
    if match:
        return match.group(1).strip()
    # Bare JSON: take the outermost object.
    start = text.find("{")
    end = text.rfind("}")
    if start >= 0 and end > start:
        return text[start : end + 1]
    raise OutputValidationError("Agent output contains no JSON object.")


def validate_agent_output(raw: str) -> AgentOutput:
    """Parse + validate raw agent text into :class:`AgentOutput`."""
    try:
        payload = json.loads(_extract_json(raw))
    except (json.JSONDecodeError, OutputValidationError) as exc:
        raise OutputValidationError(f"Agent output is not valid JSON: {exc}") from exc
    if not isinstance(payload, dict):
        raise OutputValidationError("Agent output JSON must be an object.")
    try:
        return AgentOutput.model_validate(payload)
    except ValidationError as exc:
        raise OutputValidationError(f"Agent output failed validation: {exc}") from exc


def validate_tool_call(call: ToolCallRequest) -> ToolCallRequest:
    """Validate one tool call against the tool registry schema.

    Checks: the tool exists, every argument name is allowed for that
    tool, and required arguments are present. The executor re-checks
    permissions (agent's allowed set) — this function only checks shape.
    """
    definition = TOOL_CATALOG.get(call.tool)
    if definition is None:
        raise OutputValidationError(f"Unknown tool: {call.tool!r}.")
    allowed = set(definition.parameters.get("properties", {}).keys())
    unknown = sorted(set(call.arguments) - allowed)
    if unknown:
        raise OutputValidationError(
            f"Tool {call.tool!r} does not accept argument(s): {', '.join(unknown)}."
        )
    missing = sorted(set(definition.parameters.get("required", [])) - set(call.arguments))
    if missing:
        raise OutputValidationError(
            f"Tool {call.tool!r} is missing required argument(s): {', '.join(missing)}."
        )
    return call
