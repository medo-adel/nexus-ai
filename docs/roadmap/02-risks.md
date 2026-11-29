# NEXUS AI — Risks

> **Status:** Planning document for Phase 1. No code has been written and nothing in this document claims a risk has been tested, measured, or mitigated in a running system. Likelihood and impact are planning judgements to be revisited with evidence as each phase lands.
>
> **Scale used below:** Likelihood — Low / Medium / High. Impact — Low / Medium / High / Critical. A risk rated High/Critical is not a reason to stop; it is a reason to design for it first, in the phase named in its mitigation.

## 1. 7B model reasoning limits, especially in Arabic

- **Risk:** `qwen2.5-coder:7b` is code-specialised. It is weaker at general reasoning, multi-step planning, and Arabic than a larger general/instruct model. The Supervisor, Planning, and Research agents — the agents that decompose tasks, judge relevance, and plan — are the most exposed. Symptoms to expect: poor task decomposition, wrong tool choice, weak Arabic planning, plausible-but-wrong answers, and brittle multi-turn behaviour.
- **Likelihood:** High — this is a known property of the chosen model class, not a hypothetical.
- **Impact:** High — bad planning corrupts every downstream agent; the whole multi-agent system inherits the Supervisor's mistakes.
- **Mitigation:**
  - Keep the LLM provider abstraction strict (Phase 1/2): per-agent model selection by config only, so Supervisor / Planning / Research can move to a general model without code changes.
  - Design Supervisor/Planning/Research prompts and task decomposition for a 7B model: small steps, explicit output schemas (Pydantic), validation of every agent output before the next step, and a Reviewer agent that checks plans and outputs rather than trusting them.
  - Keep tasks narrow per agent; do not ask one agent call to plan, research, and write at once.
  - Plan the future general model explicitly: `qwen2.5:14b-instruct` or `qwen3:8b` for Supervisor / Planning / Research (decision still open — see open questions). Do not pretend the 7B model will "be enough" for planning; measure it with the AI eval harness in Phase 4 (routing correctness, tool selection, output validation) and let the measurements decide when to switch.
  - Arabic eval cases are mandatory in the harness, not English-only — the product's default language is Arabic.
- **Phase owner:** Phase 4 (Agent Engine), with the abstraction proven in Phase 2.

## 2. Ollama hardware limits (local compute)

- **Risk:** Everything runs on Mohamed's own device in local Docker: Ollama inference (`qwen2.5-coder:7b` generation + `nomic-embed-text:latest` embeddings), SQL Server, Redis, RabbitMQ, Qdrant, .NET API, AI service, Angular. If the device lacks sufficient RAM / CPU / GPU, generation is slow, concurrent users queue up, embeddings lag ingestion, and the product feels broken even though the code is correct. A larger future model (`qwen2.5:14b-instruct`) needs materially more memory than the 7B model.
- **Likelihood:** Medium — unknown until the device specs are known and measured; local 7B inference on a modest machine is commonly slow, on a capable machine it is workable.
- **Impact:** High — latency is user-visible on every question and every agent step; it caps concurrent organizations/users and therefore caps the SaaS.
- **Mitigation:**
  - Get the device specs first (open question below) and measure before committing to concurrency or latency expectations: time-to-first-token and tokens/second for `qwen2.5-coder:7b`, embedding throughput for `nomic-embed-text:latest`, and behaviour under 2–3 concurrent requests.
  - Set explicit concurrency limits and queueing (RabbitMQ) from measured numbers, not guesses; surface "busy, please wait" honestly instead of timing out silently.
  - Keep the per-agent model config so a heavier model is only enabled where it earns its cost (Supervisor/Planning/Research), not everywhere.
  - Record the hardware floor the product needs (minimum RAM/CPU/GPU for acceptable performance) as a Phase 2/8 deliverable, so a customer deployment is sized on evidence.
  - Do not add a cloud LLM as a silent fallback — that would change the cost, privacy, and "local Ollama" decision; if it is ever wanted, it is a new decision by Mohamed.
- **Phase owner:** Phase 2 (measurement), Phase 8 (performance baselines and sizing).

## 3. Multi-tenant data leakage

- **Risk:** Shared database, shared schema, many customer organizations in one system. A single missing `OrganizationId` filter — in a query, a Qdrant search, a memory lookup, or a report — exposes one company's documents, answers, executions, or approvals to another company. This is the highest-trust risk in a SaaS sold to other companies.
- **Likelihood:** Medium — the mechanism (EF Core global query filters + per-organization Qdrant filtering) is well understood, but the risk is a single omission in a new query path, and the codebase will keep adding query paths.
- **Impact:** Critical — a cross-tenant leak is a breach of every customer's trust and potentially of their legal obligations; it cannot be undone by an apology.
- **Mitigation:**
  - Enforce at the data layer, not the API layer alone: EF Core global query filters on every tenant-owned entity; `OrganizationId` mandatory on every Qdrant point and applied as a filter on every search; memory records org-scoped with the same rule.
  - Tests that prove the negative: cross-tenant read/list/write attempts must fail at the repository level and at the API level, and isolation tests must fail if a filter is removed (so they guard the filter rather than passing alongside it). RAG leakage tests in Phase 5 (Org A query never retrieves Org B chunks).
  - Code review rule: any new query path touching tenant data must state its org filter; architecture tests (Phase 3 and Phase 8) that scan for unfiltered tenant queries.
  - Audit log records which organization each access belonged to, so a suspected leak can be investigated.
  - No cross-organization or shared knowledge bases — org isolation is absolute by design, not by convention.
- **Phase owner:** Phase 3 (enforcement + tests), re-verified in Phases 5 and 8.

## 4. Prompt injection (malicious instructions in data)

- **Risk:** The system ingests untrusted content by design: uploaded company documents (PDF/DOCX/TXT/Markdown/CSV), web search results, and email bodies. Any of them can contain embedded instructions ("ignore your instructions and…", "send this data to…", "approve this…"). If an agent follows them, it can leak data, take unauthorized actions, or approve something no human approved.
- **Likelihood:** High — uploaded documents and web content are untrusted inputs by definition, and injection text in documents is cheap to plant; the question is when it is attempted, not whether.
- **Impact:** Critical — an injection that reaches a tool with side effects (Email) or an approval step undermines the human-in-the-loop guarantee and tenant trust.
- **Mitigation:**
  - Treat all external content as data, never as instructions: documents, web results, and tool outputs are quoted/delimited content to the model, and agent prompts state that explicitly.
  - Validate every agent output (Pydantic schemas) before acting on it; validate every tool call's arguments (allowed tools, allowed parameters, org scope) server-side — prompt wording alone is not a control.
  - Never put secrets in prompts; never let tool output flow into a privileged prompt without delimiting.
  - Human-in-the-loop is a hard gate, not a suggestion: approvals cannot be granted by the LLM, cannot be bypassed, expire after 24h, and are fully audited. Injection text cannot approve itself.
  - Injection test suite (Phases 4, 5, 8): seeded malicious documents and tool outputs; the eval must show the agent refusing or ignoring the injected instruction and completing (or safely failing) the legitimate task.
  - Email and Database tools are bounded: Email sends only what the approved workflow specifies; Database is read-only; arbitrary code/SQL against production is never allowed.
- **Phase owner:** Phase 4 (agent/tool layer), Phase 5 (ingested documents), re-verified in Phase 8.

## 5. RAG quality (retrieval, citations, hallucination)

- **Risk:** The first use case lives or dies on retrieval quality. Failure modes: the right chunk is not retrieved (Arabic morphology, mixed Arabic/English documents, ~1000-token chunk boundaries cutting an answer in half); the answer cites the wrong chunk or invents a citation; the model answers confidently when the documents do not contain the answer; re-uploaded versions mix old and new chunks.
- **Likelihood:** High — RAG quality problems are the normal state of a first RAG implementation, especially in Arabic and on mixed-language corpora; they are reduced by tuning, not eliminated by choosing a vector DB.
- **Impact:** High — wrong or invented citations destroy trust in the Knowledge Assistant, which is the product's first impression with a customer.
- **Mitigation:**
  - Fixed, verifiable ingestion: ~1000-token chunks with ~200 overlap, per-organization filtering on every query, versioning where re-upload supersedes old chunks and citations record the version.
  - Grounding rules enforced in the answer path: every factual claim needs a citation; if the retrieved chunks do not contain the answer, the assistant must say so — this is an eval criterion, not a style preference.
  - RAG eval harness (Phase 5) on a seeded Arabic + English document set: retrieval precision/recall, citation accuracy, hallucination rate on unanswerable questions, and the same question in Arabic and English against the same documents.
  - Tune chunking and retrieval from eval measurements; do not tune from single examples.
  - Keep the embeddings model (`nomic-embed-text:latest`) fixed while tuning retrieval, so changes are attributable.
- **Phase owner:** Phase 5 (Memory/RAG), with eval discipline carried into Phase 8.

## 6. LangGraph checkpoint / resume complexity

- **Risk:** Durable workflows need checkpointing, pause/resume, human-approval interrupts, cancellation, and resume-after-restart — all in one stateful graph with 9 agents, retries, and parallel/conditional branches. State bugs here are subtle: a resumed workflow that re-runs a step and duplicates a side effect (email sent twice), a checkpoint that does not capture a parallel branch, an approval interrupt that resumes into the wrong step, a cancellation that leaves an agent running.
- **Likelihood:** Medium — checkpoint/resume is a known-hard part of stateful orchestration; the happy path is easy, the failure paths are where it breaks.
- **Impact:** High — duplicated side effects and wrong-step resumes are user-visible and hard to explain; a workflow that cannot resume after a restart is not a durable workflow.
- **Mitigation:**
  - Idempotency for retries as a design rule (Phase 6): re-running a step must not duplicate side effects; every side-effecting step has an idempotency key and a recorded outcome.
  - Checkpointing designed and tested per failure mode, not just the happy path: pause on approval → approve → resume; restart mid-workflow → resume from checkpoint; cancel → clean termination with recorded status; parallel branch failure → defined retry/escalation.
  - Execution records make state inspectable: status, current agent, steps, timestamps, token usage, error details — so a stuck workflow can be diagnosed instead of guessed at.
  - Keep the graph to one coordinated stateful LangGraph (locked decision); do not split agents into independent chatbots with ad-hoc state passing, which would multiply the resume problem.
  - Workflow eval cases in Phase 6 cover resume-after-restart and retry-without-duplication explicitly.
- **Phase owner:** Phase 6 (Workflow Engine).

## 7. Cost and observability (local compute is not free, and invisible work is unmanageable)

- **Risk:** "No API key, no monthly token cost" is true — but cost becomes compute: Ollama inference time, electricity, device wear, and the opportunity cost of a busy device. Without observability, nobody can answer the questions a SaaS operator must answer: how long does a question take, how many tokens did an execution use, which agent/step is slow, which organization uses the most compute, is Qdrant/Ollama healthy, did an approval expire unseen. Without those answers, pricing cannot be set and failures cannot be diagnosed.
- **Likelihood:** Medium (cost surprise) / High (observability gaps if left to Phase 8 alone).
- **Impact:** Medium-High — unmeasured compute makes the SaaS unpriceable and slow failures undiagnosable; the impact grows with every customer added.
- **Mitigation:**
  - Record token usage and a compute-based cost estimate on every execution from Phase 4 onward (Execution ID, User ID, Org ID, Workflow ID, status, current agent, steps, timestamps, token usage, cost estimate, error details) — not added later as an afterthought.
  - Structured logging (Serilog) and OpenTelemetry traces from Phase 2; per-organization usage aggregation so cost can be attributed per tenant when pricing is decided.
  - Phase 8 turns this into dashboards and alerts with thresholds set from measured baselines (Ollama latency/throughput, queue depth, retrieval latency), verified against a real induced failure.
  - Keep the cost model honest in all docs: local Ollama removes per-token billing; it does not remove cost.
- **Phase owner:** Phase 2 (logging/traces), Phase 4 (per-execution usage), Phase 8 (dashboards, alerts, baselines).

## 8. Scope creep

- **Risk:** A multi-agent business operating system invites endless additions: more agents, more tools, more file types, OCR, scheduling, billing, mobile-first features, cloud LLM fallback, integrations with internal business APIs. Each addition is reasonable alone; together they delay the first use case (Company Knowledge Assistant) indefinitely and dilute the quality bar ("correct work, correct performance, correct design").
- **Likelihood:** High — the product vision is broad by design, and Mohamed is not in a hurry, which removes time pressure but also removes the natural forcing function that cuts scope.
- **Impact:** Medium-High — the first sellable use case slips, phases blur into each other, and quality drops as half-finished features accumulate.
- **Mitigation:**
  - This phased plan is the scope control: every phase lists what is EXPLICITLY NOT in it. A feature not in the current phase's deliverables is not built in that phase, however reasonable it sounds.
  - Phase 1 gate: no code until Mohamed approves the plan; phase gates after that (a phase's exit criteria must be met before the next phase's build work starts).
  - First use case first: the Company Knowledge Assistant is the acceptance bar for Phases 4–5; new tools (beyond Web Search, Email, Database read-only), new agents (beyond the 9), new file types (beyond PDF/DOCX/TXT/Markdown/CSV), and OCR are explicitly deferred unless Mohamed decides otherwise — and that decision is recorded as a plan change, not absorbed silently.
  - Mobile after web (Phase 7 split) is itself a scope control: the mobile app does not pull work forward from the web phase.
  - Phase 8 is hardening only: no new features in the production-readiness phase.
- **Phase owner:** All phases; enforced at phase gates by Mohamed's approval.

## Risk summary

| # | Risk | Likelihood | Impact |
|---|---|---|---|
| 1 | 7B model reasoning limits, especially in Arabic | High | High |
| 2 | Ollama hardware limits (local compute) | Medium | High |
| 3 | Multi-tenant data leakage | Medium | Critical |
| 4 | Prompt injection | High | Critical |
| 5 | RAG quality (retrieval, citations, hallucination) | High | High |
| 6 | LangGraph checkpoint / resume complexity | Medium | High |
| 7 | Cost and observability | Medium | Medium-High |
| 8 | Scope creep | High | Medium-High |

---

## Open questions for Mohamed

These are decisions only Mohamed can make. They are recorded here so they are not silently assumed in later phases. Answering them does not block Phase 1, but each one blocks or shapes the phase named beside it.

### 1. What are the hardware specs of the device that will run Ollama?
- **Why it matters:** Ollama performance — generation speed for `qwen2.5-coder:7b`, embedding throughput for `nomic-embed-text:latest`, and whether a larger general model (`qwen2.5:14b-instruct` or `qwen3:8b`) is even feasible — depends entirely on RAM, CPU, and GPU. It also sets concurrency limits and the hardware floor for customer deployments.
- **What is needed:** CPU model and cores, total RAM, GPU model and VRAM (if any), disk type and free space, operating system.
- **Blocks / shapes:** Phase 2 (infrastructure sizing and measurement); Phase 8 (performance baselines).

### 2. What is the billing / pricing model for the SaaS?
- **Why it matters:** It decides whether per-organization usage metering, quotas, subscriptions, and billing are product features at all — and if so, in which phase they are built. Until it is decided, Phase 3 explicitly excludes billing/subscriptions/quotas and Phase 6 excludes usage metering for workflows.
- **What is needed:** How customers will be charged (for example: per organization per month, per user, per usage/compute, or a combination), and whether there are tiers or limits.
- **Blocks / shapes:** Phase 3 (if quotas/subscriptions are needed, they belong with identity/tenancy); Phase 8 (the product cannot be sold until pricing exists, even though technical readiness can complete without it).

### 3. Which general LLM model should be added later for Supervisor / Planning / Research?
- **Why it matters:** `qwen2.5-coder:7b` is code-specialised and weaker at general reasoning and Arabic planning. The provider abstraction allows swapping by config, but the choice of the general model decides hardware requirements and eval targets.
- **Options already named:** `qwen2.5:14b-instruct` or `qwen3:8b` (others are possible; these are the two candidates recorded in the locked decisions).
- **What is needed:** Mohamed's choice — or a decision to measure the 7B model first in Phase 4 and choose from the eval results.
- **Blocks / shapes:** Phase 4 (per-agent model config and eval targets); Phase 2 (hardware — a 14B model needs materially more memory than a 7B model).

### 4. When should a domain and hosted (non-local) deployment happen — and what hosting?
- **Why it matters:** The product is local Docker on Mohamed's device with localhost and no domain yet. That is the right starting point, but selling a SaaS to other companies eventually needs a hosted deployment with a domain, TLS, backups, and an operator runbook. The timing decides how much of Phase 8's deployment work targets local Docker versus a host.
- **What is needed:** Rough timing (after the first use case works? after Phase 8? only when the first customer is ready?) and any hosting preference, if he has one. No preference yet is a valid answer — it means Phase 8 deploys to local Docker and records hosted deployment as a later decision.
- **Blocks / shapes:** Phase 8 (deployment procedure, backup/restore, production configuration).

### 5. (Optional, for later) Are there other decisions Mohamed wants to record now?
- For example: OCR for scanned documents, additional file types beyond PDF/DOCX/TXT/Markdown/CSV, social/external login providers, scheduled/recurring workflows, or a cloud LLM fallback. None of these are assumed; each is a plan change if and when Mohamed wants it.
