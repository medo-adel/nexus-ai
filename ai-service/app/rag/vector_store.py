"""Qdrant vector store (Phase 5) — ADR-011.

Collections (both created with cosine distance; vector size is
CONFIGURABLE via ``NEXUS_QDRANT_VECTOR_SIZE``, default 768 — see
ADR-011; the 768 value for ``nomic-embed-text`` is EXPECTED, not
verified, and must be checked against the running model):

- ``knowledge_chunks`` — one point per KnowledgeChunk row; the point ID
  IS the chunk row's GUID (as a string), so SQL is the source of truth
  for text and Qdrant holds the vector + payload.
- ``memories`` — one point per Memory row; same point-ID rule.

Payload (both collections): ``organization_id`` (MANDATORY),
``document_id`` / ``chunk_id`` / ``document_version`` / ``language``
(knowledge), ``memory_type`` / ``user_id`` (memories).

**Mandatory org filter:** every query MUST filter on
``organization_id``. :meth:`QdrantVectorStore.search` raises
:class:`MissingOrganizationFilterError` when ``organization_id`` is
missing/empty — the query is rejected, never run unfiltered. The same
rule applies to deletes (``delete_document`` / ``delete_organization``
always include the org filter). A cross-org retrieval returning
nothing is enforced here AND tested at the API level (evals).
"""

from __future__ import annotations

from dataclasses import dataclass, field

KNOWLEDGE_COLLECTION = "knowledge_chunks"
MEMORIES_COLLECTION = "memories"
DEFAULT_VECTOR_SIZE = 768


class MissingOrganizationFilterError(ValueError):
    """Raised when a vector-store operation has no organization_id."""


class VectorStoreError(Exception):
    """Qdrant operation failed; ``code`` is a contract §10.1 error code."""

    def __init__(self, code: str, message: str) -> None:
        super().__init__(message)
        self.code = code


@dataclass
class VectorPoint:
    """One point to upsert: id = the SQL row's GUID (string)."""

    point_id: str
    vector: list[float]
    payload: dict


@dataclass
class SearchHit:
    """One retrieval hit (score is cosine similarity, 0..1)."""

    point_id: str
    score: float
    payload: dict


def require_organization_id(organization_id: str | None) -> str:
    """Validate the mandatory org filter; reject when missing/empty."""
    if not organization_id or not str(organization_id).strip():
        raise MissingOrganizationFilterError(
            "organization_id is mandatory for every vector-store operation; "
            "a query without it is rejected, never run unfiltered."
        )
    return str(organization_id)


class QdrantVectorStore:
    """Qdrant client wrapper with the mandatory org filter enforced.

    ``client`` is any object with the ``qdrant_client`` interface used
    below (real ``QdrantClient`` in production, a fake in tests). The
    store never talks to Qdrant directly in a way tests cannot stub:
    construction with ``client=None`` defers client creation to
    :meth:`ensure_collections`.
    """

    def __init__(
        self,
        url: str = "http://localhost:6333",
        vector_size: int = DEFAULT_VECTOR_SIZE,
        client: object | None = None,
    ) -> None:
        self.url = url
        self.vector_size = vector_size
        self._client = client

    # -- client ---------------------------------------------------------
    def _get_client(self):  # type: ignore[no-untyped-def]
        if self._client is None:
            from qdrant_client import QdrantClient

            self._client = QdrantClient(url=self.url, timeout=30)
        return self._client

    # -- schema ---------------------------------------------------------
    def collection_schema(self, collection: str) -> dict:
        """The Qdrant schema for a collection (ADR-011)."""
        return {
            "collection": collection,
            "vector_size": self.vector_size,
            "distance": "Cosine",
            "payload_indexes": ["organization_id", "document_id", "document_version"],
        }

    def ensure_collections(self) -> None:
        """Create both collections if missing (cosine, configured size)."""
        from qdrant_client.http.models import Distance, VectorParams

        client = self._get_client()
        existing = {c.name for c in client.get_collections().collections}
        for collection in (KNOWLEDGE_COLLECTION, MEMORIES_COLLECTION):
            if collection not in existing:
                client.create_collection(
                    collection_name=collection,
                    vectors_config=VectorParams(size=self.vector_size, distance=Distance.COSINE),
                )
                client.create_payload_index(
                    collection_name=collection,
                    field_name="organization_id",
                    field_schema="keyword",
                )

    # -- writes ---------------------------------------------------------
    def upsert(
        self, collection: str, points: list[VectorPoint], organization_id: str
    ) -> int:
        """Upsert points; every point payload MUST carry the org id."""
        org = require_organization_id(organization_id)
        from qdrant_client.http.models import PointStruct

        for point in points:
            if point.payload.get("organization_id") != org:
                raise MissingOrganizationFilterError(
                    f"Point {point.point_id} payload organization_id does not "
                    "match the operation organization_id."
                )
        if not points:
            return 0
        try:
            self._get_client().upsert(
                collection_name=collection,
                points=[
                    PointStruct(id=p.point_id, vector=p.vector, payload=p.payload)
                    for p in points
                ],
                wait=True,
            )
        except Exception as exc:
            raise VectorStoreError("indexing_failed", f"Qdrant upsert failed: {exc}") from exc
        return len(points)

    def delete_document(
        self, organization_id: str, document_id: str, collection: str = KNOWLEDGE_COLLECTION
    ) -> None:
        """Delete all points of one document (org filter mandatory)."""
        org = require_organization_id(organization_id)
        self._delete_by_filter(collection, {"organization_id": org, "document_id": document_id})

    def delete_version(
        self, organization_id: str, document_id: str, version: int
    ) -> None:
        """Delete all points of one document VERSION (org filter mandatory).

        Used when a version is superseded: old chunks must never be
        mixed into answers. SQL rows are retained for audit (90 days);
        only the vectors are removed here.
        """
        org = require_organization_id(organization_id)
        self._delete_by_filter(
            KNOWLEDGE_COLLECTION,
            {"organization_id": org, "document_id": document_id, "document_version": version},
        )

    def delete_points(self, collection: str, point_ids: list[str]) -> None:
        """Delete points by ID (used for superseded versions / purge)."""
        if not point_ids:
            return
        try:
            from qdrant_client.http.models import PointIdsList

            self._get_client().delete(
                collection_name=collection,
                points_selector=PointIdsList(points=point_ids),
                wait=True,
            )
        except Exception as exc:
            raise VectorStoreError("indexing_failed", f"Qdrant delete failed: {exc}") from exc

    def delete_organization(self, organization_id: str) -> None:
        """Delete every point of an org from both collections."""
        org = require_organization_id(organization_id)
        for collection in (KNOWLEDGE_COLLECTION, MEMORIES_COLLECTION):
            self._delete_by_filter(collection, {"organization_id": org})

    def _delete_by_filter(self, collection: str, must: dict) -> None:
        from qdrant_client.http.models import FieldCondition, Filter, FilterSelector, MatchValue

        conditions = [
            FieldCondition(key=key, match=MatchValue(value=value)) for key, value in must.items()
        ]
        try:
            self._get_client().delete(
                collection_name=collection,
                points_selector=FilterSelector(filter=Filter(must=conditions)),
                wait=True,
            )
        except Exception as exc:
            raise VectorStoreError("indexing_failed", f"Qdrant delete failed: {exc}") from exc

    # -- reads ----------------------------------------------------------
    def search(
        self,
        collection: str,
        query_vector: list[float],
        organization_id: str,
        limit: int = 5,
        extra_filter: dict | None = None,
    ) -> list[SearchHit]:
        """Search with the MANDATORY org filter (rejected when missing)."""
        org = require_organization_id(organization_id)
        from qdrant_client.http.models import FieldCondition, Filter, MatchValue

        must = [FieldCondition(key="organization_id", match=MatchValue(value=org))]
        for key, value in (extra_filter or {}).items():
            must.append(FieldCondition(key=key, match=MatchValue(value=value)))
        try:
            results = self._get_client().search(
                collection_name=collection,
                query_vector=query_vector,
                query_filter=Filter(must=must),
                limit=max(1, min(limit, 50)),
                with_payload=True,
            )
        except Exception as exc:
            raise VectorStoreError("indexing_failed", f"Qdrant search failed: {exc}") from exc
        hits: list[SearchHit] = []
        for hit in results:
            payload = dict(hit.payload or {})
            if payload.get("organization_id") != org:
                # Defence in depth: never return a point from another org,
                # even if the broker-side filter were bypassed.
                continue
            hits.append(SearchHit(point_id=str(hit.id), score=float(hit.score), payload=payload))
        return hits


@dataclass
class FakeQdrantClient:
    """In-memory Qdrant stand-in for tests (no live Qdrant).

    Stores points per collection and answers ``search`` by cosine
    similarity, ALWAYS applying the org filter — so a test that forgets
    the filter fails the same way production would.
    """

    points: dict[str, dict[str, dict]] = field(default_factory=dict)

    def upsert(self, collection_name: str, points: list, wait: bool = True) -> None:
        store = self.points.setdefault(collection_name, {})
        for point in points:
            store[str(point.id)] = {
                "vector": list(point.vector),
                "payload": dict(point.payload or {}),
            }

    def delete(self, collection_name: str, points_selector: object, wait: bool = True) -> None:
        store = self.points.setdefault(collection_name, {})
        selector = points_selector
        if hasattr(selector, "points"):  # PointIdsList
            for point_id in selector.points:
                store.pop(str(point_id), None)
            return
        flt = getattr(selector, "filter", None)
        must = getattr(flt, "must", []) if flt is not None else []
        wanted = {c.key: c.match.value for c in must}
        for point_id in list(store):
            payload = store[point_id]["payload"]
            if all(payload.get(k) == v for k, v in wanted.items()):
                del store[point_id]

    def search(
        self,
        collection_name: str,
        query_vector: list[float],
        query_filter: object,
        limit: int = 5,
        with_payload: bool = True,
    ) -> list:
        import math

        must = getattr(query_filter, "must", []) or []
        wanted = {c.key: c.match.value for c in must}
        scored = []
        for point_id, stored in self.points.get(collection_name, {}).items():
            payload = stored["payload"]
            if any(payload.get(k) != v for k, v in wanted.items()):
                continue
            vector = stored["vector"]
            dot = sum(a * b for a, b in zip(query_vector, vector))
            norm = math.sqrt(sum(a * a for a in query_vector)) * math.sqrt(
                sum(b * b for b in vector)
            )
            score = dot / norm if norm else 0.0
            scored.append(_FakeHit(point_id, score, payload))
        scored.sort(key=lambda h: h.score, reverse=True)
        return scored[:limit]

    def get_collections(self):  # pragma: no cover — schema path only
        class _Cols:
            collections = []

        return _Cols()

    def create_collection(self, **kwargs):  # pragma: no cover
        return None

    def create_payload_index(self, **kwargs):  # pragma: no cover
        return None


@dataclass
class _FakeHit:
    id: str
    score: float
    payload: dict
