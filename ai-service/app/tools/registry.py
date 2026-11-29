"""Tool registry — the three first tools only (Phase 4).

Tool codes are the v1 contract codes (docs/api/01-rest-api-contracts.md
§7.1): ``web_search``, ``email``, ``database_readonly``. The entities
doc (§6.3) shows example codes (``email_send``, ``database_read``) that
differ; the contract codes are canonical here and in the .NET seed
(see docs/handover/phase4.md, deviation 3).

Each definition carries its JSON parameter schema, its read-only flag,
and whether every call requires a human approval. The executor — not
prompt wording — enforces who may call what.
"""

from __future__ import annotations

from dataclasses import dataclass, field

# The 9 agent types.
AGENT_TYPES = (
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


@dataclass(frozen=True)
class ToolDefinition:
    """One tool in the catalog: schema, permission name, executor."""

    code: str
    name: str
    description: str
    category: str
    is_read_only: bool
    requires_approval: bool
    parameters: dict = field(default_factory=dict)


TOOL_CATALOG: dict[str, ToolDefinition] = {
    "web_search": ToolDefinition(
        code="web_search",
        name="Web Search",
        description="Searches the public web. Results are untrusted external content.",
        category="Search",
        is_read_only=True,
        requires_approval=False,
        parameters={
            "type": "object",
            "properties": {
                "query": {"type": "string", "description": "Search query."},
                "max_results": {"type": "integer", "description": "Max results (1-10)."},
            },
            "required": ["query"],
        },
    ),
    "email": ToolDefinition(
        code="email",
        name="Email",
        description=(
            "Sends organisation email. Sending ALWAYS requires a human "
            "approval in v1 (docs/api/01-rest-api-contracts.md §13.1)."
        ),
        category="Email",
        is_read_only=False,
        requires_approval=True,
        parameters={
            "type": "object",
            "properties": {
                "to": {"type": "array", "description": "Recipient email addresses."},
                "subject": {"type": "string", "description": "Email subject."},
                "body": {"type": "string", "description": "Email body (plain text)."},
                "approval_id": {
                    "type": "string",
                    "description": "ID of the human approval that authorised this send.",
                },
            },
            "required": ["to", "subject", "body", "approval_id"],
        },
    ),
    "database_readonly": ToolDefinition(
        code="database_readonly",
        name="Database (read-only)",
        description=(
            "Read-only queries against the organisation's connected data. "
            "Only allow-listed named query templates, parameterised; never "
            "arbitrary SQL from the LLM."
        ),
        category="Database",
        is_read_only=True,
        requires_approval=False,
        parameters={
            "type": "object",
            "properties": {
                "template": {
                    "type": "string",
                    "description": "Allow-listed query template name.",
                },
                "parameters": {
                    "type": "object",
                    "description": "Template parameters (validated server-side).",
                },
            },
            "required": ["template"],
        },
    ),
}

# Default per-agent tool grants (mirrors the .NET AgentSeed). The
# executor enforces these; the LLM is never trusted to self-restrict.
DEFAULT_AGENT_TOOLS: dict[str, frozenset[str]] = {
    "supervisor": frozenset({"web_search", "database_readonly"}),
    "planning": frozenset({"database_readonly"}),
    "research": frozenset({"web_search", "database_readonly"}),
    "developer": frozenset({"database_readonly"}),
    "database": frozenset({"database_readonly"}),
    "testing": frozenset({"database_readonly"}),
    "reviewer": frozenset({"web_search", "database_readonly"}),
    "documentation": frozenset({"web_search"}),
    "analyst": frozenset({"web_search", "database_readonly"}),
}

# Email is allowed for the agents that draft outbound content, and only
# with an approval (the approval gate is the real control; this set just
# keeps agents that never draft mail from calling it at all).
EMAIL_ALLOWED_AGENTS = frozenset({"supervisor", "research", "documentation", "analyst"})


def get_tool(code: str) -> ToolDefinition | None:
    """Return the tool definition for ``code``, or None when unknown."""
    return TOOL_CATALOG.get(code)


def allowed_tools_for_agent(agent_type: str) -> frozenset[str]:
    """Return the default tool set for ``agent_type`` (unknown agent: none)."""
    allowed = set(DEFAULT_AGENT_TOOLS.get(agent_type.lower(), frozenset()))
    if agent_type.lower() in EMAIL_ALLOWED_AGENTS:
        allowed.add("email")
    return frozenset(allowed)
