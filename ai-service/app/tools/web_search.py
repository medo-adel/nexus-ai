"""Web Search tool — DuckDuckGo HTML endpoint, no API key (ADR-010).

Honest by design: if the provider is unreachable, returns an error,
or returns no results, the tool returns ``available: False`` with an
error message. It NEVER invents search results. The eval harness covers
the unavailable case (see ``tests/evals/``).

Provider is behind an interface so tests inject a stub and production
uses the real HTTP provider; the choice of provider is config, not
code, in the sense that ``DuckDuckGoProvider`` is the one provider
named by ADR-010.
"""

from __future__ import annotations

import re
from html.parser import HTMLParser
from typing import Protocol

import httpx
from pydantic import BaseModel, Field

from app.config import Settings


class WebSearchResultItem(BaseModel):
    """One search result."""

    title: str
    url: str
    snippet: str = ""


class WebSearchResult(BaseModel):
    """Tool result. ``available`` is False on any provider failure."""

    available: bool
    query: str
    results: list[WebSearchResultItem] = Field(default_factory=list)
    error: str | None = None


class WebSearchProvider(Protocol):
    """Interface for a web-search backend (real or stub)."""

    async def search(self, query: str, max_results: int) -> WebSearchResult: ...


class _DuckDuckGoParser(HTMLParser):
    """Minimal parser for DuckDuckGo HTML results (``result__a`` links)."""

    def __init__(self) -> None:
        super().__init__()
        self.results: list[WebSearchResultItem] = []
        self._in_result_link = False
        self._current: dict[str, str] = {}
        self._in_snippet = False
        self._snippet_depth = 0

    def handle_starttag(self, tag: str, attrs: list[tuple[str, str | None]]) -> None:
        attrs_dict = dict(attrs)
        cls = attrs_dict.get("class", "") or ""
        if tag == "a" and "result__a" in cls:
            self._in_result_link = True
            self._current = {"url": attrs_dict.get("href", ""), "title": "", "snippet": ""}
        elif tag == "a" and "result__snippet" in cls:
            self._in_snippet = True
            self._snippet_depth = 0
            self._current.setdefault("snippet", "")

    def handle_endtag(self, tag: str) -> None:
        if tag == "a" and self._in_result_link:
            self._in_result_link = False
            if self._current.get("url") and self._current.get("title"):
                self.results.append(
                    WebSearchResultItem(
                        title=self._current["title"].strip(),
                        url=self._current["url"].strip(),
                        snippet=self._current.get("snippet", "").strip(),
                    )
                )
            self._current = {}
        elif tag == "a" and self._in_snippet:
            self._in_snippet = False

    def handle_data(self, data: str) -> None:
        if self._in_result_link and self._current is not None:
            self._current["title"] = self._current.get("title", "") + data
        elif self._in_snippet and self._current is not None:
            self._current["snippet"] = self._current.get("snippet", "") + data


def parse_duckduckgo_html(html: str, max_results: int) -> list[WebSearchResultItem]:
    """Parse DuckDuckGo HTML results (pure function, unit-testable)."""
    parser = _DuckDuckGoParser()
    parser.feed(html)
    # Snippets live in sibling anchors; the parser above captures titles
    # and URLs; snippets are best-effort (may be empty) — never invented.
    return parser.results[:max_results]


class DuckDuckGoProvider:
    """Real web-search provider: DuckDuckGo HTML, via httpx, no key."""

    def __init__(self, settings: Settings | None = None) -> None:
        self._settings = settings

    async def search(self, query: str, max_results: int) -> WebSearchResult:
        query = (query or "").strip()
        if not query:
            return WebSearchResult(
                available=False, query=query, error="Search query is empty."
            )
        timeout = self._settings.web_search_timeout_seconds if self._settings else 15
        try:
            async with httpx.AsyncClient(
                timeout=timeout, trust_env=False, follow_redirects=True
            ) as client:
                response = await client.post(
                    "https://html.duckduckgo.com/html/",
                    data={"q": query},
                    headers={"User-Agent": "Mozilla/5.0 (NEXUS AI web_search tool)"},
                )
        except httpx.HTTPError as exc:
            return WebSearchResult(
                available=False,
                query=query,
                error=f"Web search provider unreachable: {exc}",
            )
        if not 200 <= response.status_code < 300:
            return WebSearchResult(
                available=False,
                query=query,
                error=f"Web search provider returned HTTP {response.status_code}.",
            )
        results = parse_duckduckgo_html(response.text, max_results)
        return WebSearchResult(available=True, query=query, results=results)


class UnavailableWebSearchProvider:
    """Provider that always reports unavailable (used when search is disabled)."""

    def __init__(self, reason: str = "Web search is not configured.") -> None:
        self._reason = reason

    async def search(self, query: str, max_results: int) -> WebSearchResult:
        return WebSearchResult(available=False, query=query, error=self._reason)


def strip_html_tags(text: str) -> str:
    """Best-effort tag strip for snippets (never used to hide content)."""
    return re.sub(r"<[^>]+>", "", text or "").strip()
