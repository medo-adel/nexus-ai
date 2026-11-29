# Performance baselines (Phase 8)

## Rule

No threshold in this file is guessed. A threshold exists only after a
measurement on Mohamed's device produced it. Until then every
threshold is **TBD**. The stubbed numbers below are regression
tripwires for CI, never production claims.

## 1. Stubbed measurements (this VM, 2026-11-29)

Measured by `ai-service/tests/unit/test_performance_baseline.py`
(`pytest -s` prints the `PERF[stubbed]` lines). Stubs: keyword
embeddings + in-memory fake Qdrant; `StubLLMProvider` returning canned
JSON. No Ollama, no Qdrant, no network.

| Measurement | Result (this VM) | What it proves |
|---|---|---|
| Chunking `handbook_en.txt` (520 chars) | ~0.1 ms, 1 chunk | Chunking is pure Python and sub-millisecond on small docs |
| Chunking `handbook_ar.txt` (438 chars) | ~0.1 ms, 1 chunk | Same for Arabic |
| Retrieval "annual leave" (stubbed) | ~0.3 ms, 1 chunk | Retrieval path works end-to-end with stubbed embeddings |
| Retrieval "الإجازة السنوية" (stubbed) | ~0.1 ms, 1 chunk | Same in Arabic; correct document wins |
| Full graph run, stub LLM (6 steps) | ~0.06–0.07 s, prompt=60 completion=120 tokens | Graph overhead (no model) is ~0.07 s for a 6-agent run |

Notes: the fixtures are tiny (~500 chars), so the chunking/retrieval
times are dominated by timer noise — read them as "< 1 ms", not as
precise rates. The graph number is the useful one: any future
regression that pushes the stubbed 6-step run far above ~0.1 s means
graph overhead grew, not the model.

## 2. Device measurement procedure (Mohamed's device)

Run with the stack up (`dev-up.ps1`), models pulled
(`seed-ollama.ps1`), on the machine the product will actually run on.
Record the hardware first (CPU, RAM, GPU if any, disk type) — every
number below is meaningless without it.

### A. Ollama generation — `qwen2.5-coder:7b`

```powershell
# Time to first token + tokens/sec for a typical agent prompt.
# Run 3 times and keep the median.
Measure-Command { ollama run qwen2.5-coder:7b "Summarise in two sentences: the annual leave policy is 21 working days." }
# For tokens/sec, use the Ollama API and count output tokens over time:
#   POST http://localhost:11434/api/generate {"model":"qwen2.5-coder:7b","prompt":"...","stream":false}
#   -> response.eval_count / (response.eval_duration / 1e9) = tokens/sec
```

Record: time-to-first-token (s), tokens/sec, `eval_count`,
`total_duration`. Repeat with a long prompt (~2,000 tokens of
handbook text) — generation is usually prompt-bound, not output-bound.

### B. Ollama embeddings — `nomic-embed-text:latest`

```powershell
# POST http://localhost:11434/api/embed {"model":"nomic-embed-text:latest","input":"..."}
# Time 100 short texts and 10 long texts (one handbook page each).
```

Record: ms per embedding (short/long), embeddings/sec, and confirm the
vector size is 768 (the size Qdrant expects — see `.env.example`).

### C. End-to-end latencies (in the product, not curl)

Use the web UI with a stopwatch, or the API with `Measure-Command`,
and record each step separately:

1. Upload a 10-page document → time until status `indexed`.
2. Ask a question grounded in that document → time until the answer.
3. Run the standard ad-hoc task "Summarise the quarterly report"
   (the same task the stubbed test runs) → time until `completed`,
   and the token counts from the execution detail page.
4. Approval flow: request an approval → time until it appears for the
   approver; approve → time until the execution resumes.

### D. Behaviour under 2–3 concurrent requests

Start 2, then 3, concurrent runs of the task in (C.3) (different
browser tabs / API calls). Record for each run: total time, whether
any run failed or timed out, and Ollama's behaviour (it queues by
default on CPU-only machines — note whether runs serialize or slow
down together). This decides the concurrency limit to document for
operators: the product must never silently queue work without the
user seeing it.

### E. Concurrency limits (what to set, after measuring)

- API: `Nexus:RateLimits` defaults are 120/user/min and 1000/org/min
  (see `appsettings.json`). Do not change them until (D) shows real
  contention.
- Ollama: no limit is configured in the product. If (D) shows
  degradation at 2–3 concurrent generations, the operator limit is
  "one generation at a time per device" until hardware changes.

## 3. Results template (fill in on the device)

```text
Date:
Device: CPU / RAM / GPU / disk / OS:
Ollama: qwen2.5-coder:7b + nomic-embed-text:latest (versions from `ollama list`)

A. Generation (qwen2.5-coder:7b)
   short prompt: TTFT ___ s, ___ tokens/sec, eval_count ___
   long prompt (~2000 tokens): TTFT ___ s, ___ tokens/sec
B. Embeddings (nomic-embed-text:latest)
   short text: ___ ms each, ___ /sec
   long text: ___ ms each
   vector size: ___ (expect 768)
C. End-to-end
   upload 10 pages -> indexed: ___ s
   grounded ask -> answer: ___ s
   standard task -> completed: ___ s, tokens prompt ___ / completion ___
   approval request -> visible: ___ s; approve -> resume: ___ s
D. Concurrency
   2 concurrent runs: each ___ s, failures ___
   3 concurrent runs: each ___ s, failures ___
   Ollama behaviour: serialises / slows together / other ___
E. Thresholds derived (fill only from the numbers above)
   API p95 latency alert: ___
   execution duration alert: ___
   Ollama latency alert: ___
```

## 4. Sizing check (documented, not load-tested live)

Checked against the design (Phase 1 architecture) without a live load
test — the stack never ran in this VM:

- **SQL Server 2022 Developer** (compose): fine for local
  single-tenant-per-org data at this scale; the retention purge keeps
  tables bounded (see `docs/database/02-entities.md` §4).
- **Redis 7-alpine**: cache + rate-limit store + idempotency; memory
  only, no persistence configured — acceptable (all three uses are
  rebuildable), recorded so nobody is surprised.
- **RabbitMQ 3-management-alpine**: outbox relay + event consumers;
  in-flight messages are not backed up (see backup doc) — acceptable
  for local use, must be revisited before any hosted deployment.
- **Qdrant (latest)**: collections `knowledge_chunks` + `memories`,
  vector size 768. Qdrant `latest` is unpinned — pin it before a
  release (see handover open item).
- **Ollama**: the only component whose sizing depends on hardware
  (see Risk 2 in `docs/roadmap/02-risks.md`). The device measurement
  above is what decides the hardware floor; nothing here asserts one.
