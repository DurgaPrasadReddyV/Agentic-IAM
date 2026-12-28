<div align="center">

# 🛡️ Enterprise Agentic IAM Architecture

**Production-grade reference architecture combining Identity & Access Management (IAM) microservices with bounded, auditable LLM & agentic workflows.**

[![Architecture](https://img.shields.io/badge/Architecture-Enterprise%20Agentic%20IAM-0F4C81?style=for-the-badge&logo=shield&logoColor=white)](docs/architecture/architecture.md)
[![IAM Domains](https://img.shields.io/badge/IAM%20Domains-9%20Core%20%7C%2013%20Services-1D7A85?style=for-the-badge&logo=okta&logoColor=white)](docs/architecture/iam-services.md)
[![Walkthroughs](https://img.shields.io/badge/Request%20Walkthroughs-6%20Use%20Cases%20%2B%201%20Implemented-2E7D32?style=for-the-badge&logo=sequence&logoColor=white)](docs/architecture/request-flow-walkthrough.md)

![LLM Safety](https://img.shields.io/badge/Pattern-Tool%20Calls%20as%20Proposals-B45309?style=flat-square)
![AuthZ](https://img.shields.io/badge/Identity-User%20Token%20Propagation-0369A1?style=flat-square)
![Workflows](https://img.shields.io/badge/Runtime-Durable%20Execution%20%2B%20HITL-4338CA?style=flat-square)
![Docs](https://img.shields.io/badge/Diagrams-Mermaid%20Native-EC4899?style=flat-square)

</div>

---

## 📋 Overview

This repository provides a complete blueprint for designing and operating an **Agentic Identity and Access Management (IAM) platform** at enterprise scale. It bridges two disciplines:

1. **Enterprise IAM Domain Engineering** — Treating Identity Governance & Administration (IGA) as the central business platform alongside Access Management (AM), Privileged Access Management (PAM), Directory Services, and Machine Identity Management, decomposed into **13 bounded-context microservices**.
2. **Production LLM System Design** — Treating an LLM application like a distributed system with **one non-deterministic component**: the model generates one token at a time, relies solely on its context window for memory, and emits **tool calls as untrusted proposals** rather than direct executions. Every side effect passes through deterministic code, user-delegated authorization, durable workflow checkpointing, guardrails, and human-in-the-loop (HITL) approvals.

> **Core Design Principle:** *Pick the simplest stage (Stages 0–6) that satisfies each IAM requirement. Keep state-changing IAM mutations inside deterministic workflows, and confine open-ended reasoning strictly to bounded, read-only investigation nodes.*

---

## 🖼️ Visual Architecture

### Redesigned Architecture Diagram

![Agentic IAM — Implemented PlatformCore Architecture](docs/assets/images/agentic-iam-implementation.png)

### High-Level System Blueprint (GitHub-Native Mermaid)

```mermaid
flowchart TB
    subgraph Client["👤 Channels & Identity Entry"]
        U["Employee / Manager / Admin / Security Analyst"]
        IdP["🔐 Ingress Gateway (OIDC / mTLS / Quotas)<br/>(AM & SSO · User Identity Propagated)"]
    end

    subgraph Agentic["🧠 Agentic Platform Control Plane"]
        IG["🛡️ Input Guardrails<br/>(Normalize · Size · PII Scrub · Prompt-Injection Screen)"]
        IR["🔀 Intent Router<br/>(Finite Paths Only: Route by Intent / Event)"]
        CB["📚 Context Builder + File Store<br/>(Scoped Policies · RBAC/ABAC · Prompt Cache)"]
        ORCH["⚙️ Orchestrator<br/>(Selects Exactly One Specialist Agent)"]
        SPEC["🧩 6 Specialist Agents (implemented)<br/>(Lifecycle · Access Req · Cert · Risk RO · Policy Critic · Identity Query)"]
        MG["🌐 Model Gateway<br/>(Provider Keys · Tiered Routing · Quotas · Failover)"]
        LLM["🤖 Model Provider(s)<br/>(External LLM APIs / On-Prem)"]
        TR["🧰 Tool Runtime & Sandbox<br/>(Registry · User Token AuthZ · Bounded Loop)"]
        WR["⏱️ Workflow Shell (Durable Execution)<br/>(Checkpoints · Tracing · PII Scrub · Version-Pinned Journeys)"]
        OV["✅ Output Guardrails<br/>(Schema-Validated · Policy · No False Commitments)"]
    end

    subgraph Critic["✋ Human-in-the-Loop + Critic Pipeline"]
        HITL["Draft + Evidence Pack → Deterministic Critic (SoD/RBAC/ABAC)<br/>→ Agent Critic (Rubric Only) → Approval (Human)<br/>→ Deterministic Executor (Only Writer → S7)"]
    end

    subgraph IAM["🏛️ 13 Enterprise IAM Microservices (S1–S13) + PAM & NHI"]
        IGA["📋 Core IGA & Governance<br/>(S1 Identity · S2 Lifecycle · S3 App Catalog · S4 Entitlements · S5 Request · S6 Approval · S9 Cert · S10 Policy)"]
        PROV["⚡ Execution & Sync<br/>(S7 Provisioning · S8 Connectors · S11 Reconciliation)"]
        SEC["🚨 Security, Audit & PAM<br/>(S12 Audit & Reporting · S13 Identity Risk · PAM + NHI)"]
    end

    subgraph Targets["🖥️ IAM Connectors & Target Systems"]
        DIR["📁 AD Connector (LDAP) → Active Directory"]
        ENTRA["☁️ Entra Connector (Read-Only Sync) → Entra ID"]
        APPS["🗄️ SQL · Linux/Unix · REST/SaaS Connectors & Targets"]
        PAM["🔑 Vault / Scoped Credentials & SIEM"]
    end

    subgraph Obs["📊 Horizontal Cross-Cutting Plane"]
        TRACE["🔎 Tracing · Audit Trails · SIEM · Offline Evals"]
    end

    U --> IdP --> IG --> IR
    IR --> CB --> ORCH
    ORCH --> SPEC
    SPEC <--> MG <--> LLM
    SPEC <-->|"Tool Call Proposals (JSON)"| TR
    TR -->|"Read / Delegated User JWT"| IGA
    ORCH <--> WR
    WR <--> HITL
    HITL -->|"Only Writer → S7"| PROV
    WR --> OV --> U
    PROV --> DIR & ENTRA & APPS & PAM
    IGA --> SEC
    PROV --> SEC
    Agentic -.-> TRACE
    IAM -.-> TRACE
```

> The diagram above is the **reference architecture**. The implemented PlatformCore in this repo
> realises it with **6 specialist agents** (`SpecialistCatalog` in
> `src/AgenticIam.PlatformCore/Specialists.cs`): Lifecycle, Access Request, Certification, Risk
> (read-only), Policy Critic (agent critic), and Identity Query (read-only). There is **no PAM or
> Machine-Identity specialist**: privileged requests reuse the Access Request specialist, and PAM /
> NHI exist as demo services only (see [docs/architecture/architecture.md](docs/architecture/architecture.md) §6 for the
> implemented component map, and the "Implemented in this repo" notes in
> [docs/architecture/request-flow-walkthrough.md](docs/architecture/request-flow-walkthrough.md)).

---

## 📸 Visual Tour — the demo running

Screenshots from a local Aspire run (real model via OpenRouter; *"I need read-only access to the Q4 finance warehouse"* as Alice, approved by Bob):

| Aspire dashboard — all 17 resources Running | Chat UI — approval gate (manager) with pipeline interaction map |
| :--- | :--- |
| ![Aspire dashboard — 17 resources running](docs/assets/images/screenshots/aspire-dashboard.png) | ![Chat UI approval pending](docs/assets/images/screenshots/chat-approval-pending.png) |

| Chat UI — journey Completed, `ent-wh-read` provisioned | State dashboard after provisioning (`job-001` / `req-004`) |
| :--- | :--- |
| ![Chat journey completed](docs/assets/images/screenshots/chat-journey-completed.png) | ![State dashboard after journey](docs/assets/images/screenshots/state-after-journey.png) |

Console/log excerpt: [`console-excerpt.txt`](docs/assets/images/screenshots/console-excerpt.txt) — AppHost startup, Aspire resource-ready lines, PlatformCore health, provisioning state, and the checkpointed journey events for the run above. The pre-journey state dashboard is [`state-dashboard.png`](docs/assets/images/screenshots/state-dashboard.png) and the chat start screen is [`chat-ui.png`](docs/assets/images/screenshots/chat-ui.png), in the same folder.

---

## 🔄 Core Enterprise IAM Flows Explained

The architecture supports the **five major enterprise IAM platforms** plus cross-cutting security analytics, policy, audit, and integration flows:

### 1. 🧾 Identity Lifecycle Flow (IGA — Joiner / Mover / Leaver)
An authoritative HR event (hire, department transfer, or termination) enters the platform and triggers identity creation, update, or revocation across all connected systems.
- **Trigger & Correlation:** Authoritative HR source feeds the **Identity Lifecycle Service**, which matches and updates the canonical record in the **Identity Service** (covering employees, contractors, vendors, and linked service accounts).
- **Governance Mapping:** Organizational hierarchy sync and the **Policy Engine** (RBAC/ABAC) calculate birthright roles and revoke stale entitlements on department moves.
- **Execution & Verification:** The **Provisioning Orchestrator** dispatches connector actions (AD, LDAP, SQL, REST, Linux), followed by the **Reconciliation Service** comparing actual target state against expected policy state.
- **Agentic Assist:** An AI workflow summarizes role deltas for mover events, flags orphaned accounts, and drafts offboarding checklists—while deterministic durable workflows enforce termination SLAs.

### 2. 📝 Access Request, Governance & Provisioning Flow
Controls how users discover, justify, approve, and receive access to enterprise applications without violating least privilege or Segregation of Duties (SoD).
- **Discovery & Intent:** Users submit natural-language requests (e.g., *"I need read-only access to the Q4 Finance warehouse"*). The **Intent Router** separates pure policy Q&A from state-changing access requests.
- **Policy & Risk Pre-Check:** The **Context Builder** injects **Entitlement Catalog**, **Application Catalog**, and **Policy Engine** rules (RBAC/ABAC/SoD conflicts). The LLM proposes a structured request payload—never a direct grant.
- **Durable Approval Orchestration:** The **Workflow Runtime** checkpoints state and pauses for multi-level approvals via the **Approval Workflow Service** (Manager, Application Owner, or delegated approver), enforcing SLA timeouts and escalations.
- **Authorized Provisioning:** Upon approval, the **Tool Runtime** validates arguments and calls the **Provisioning Orchestrator** with propagated identity context. **Connector Services** create accounts, update groups, assign roles, and record immutable evidence in **Reporting & Audit**.

### 3. 🔐 Authentication, Federation & Adaptive SSO Flow (AM)
Verifies user identity on every request and preserves that identity end-to-end across both the agentic plane and downstream IAM tools.
- **Protocols & Assurance:** Enforces SSO, MFA, passwordless authentication, and federation (**SAML, OAuth 2.0, OIDC**) with adaptive/risk-based step-up challenges driven by the **Identity Risk Service**.
- **No Blind Service-Account Execution:** Every inbound request carries a verified user identity/token. When the LLM proposes a tool call, the **Tool Runtime** asks: *"Can **this user**, through **this assistant**, execute **this tool** with **these arguments**?"*
- **Token Propagation:** Downstream IAM microservices enforce row/record-level authorization using the delegated user context (with explicit actor/on-behalf-of audit claims distinguishing the human initiator from the agent).

### 4. 🔑 Privileged Access (PAM) & Just-in-Time (JIT) Flow
Protects elevated credentials, production admin roles, and emergency break-glass access through strict time-bounding and mandatory human oversight.
- **Zero Standing Privilege:** The platform keeps privileged accounts discovered, vaulted, and rotated; requests elevate strictly for a bounded TTL (Just-in-Time).
- **Hard Guardrail Boundary:** Break-glass or privileged elevation requests always cross the **Workflow Runtime** into mandatory **HITL approval** (often dual-control/SecOps + Manager) with session monitoring and recording enabled.
- **Automated Expiration & Reconciliation:** Once the JIT window expires, the durable workflow automatically revokes elevation via **Provisioning Orchestrator** and confirms removal via **Reconciliation Service**.

### 5. 🤖 Machine Identity (NHI), Certification & ITDR Flow
Extends governance beyond human users to service accounts, workloads, API keys, certificates/PKI, periodic access reviews, and active threat detection.
- **Non-Human Identity (NHI) Hygiene:** Tracks ownership, expiration, and blast radius for service accounts, managed identities, API keys, and certificates; orchestrates zero-downtime automated credential rotation with owner confirmation for high-impact services.
- **Access Certification Campaigns:** The **Certification Service** schedules manager, app-owner, entitlement, and privileged access reviews. Bounded read-only agents gather usage telemetry, detect orphaned/unused entitlements, and draft review recommendations—while human certifiers make the final **Keep / Revoke** decision.
- **Identity Threat Detection & Response (ITDR):** The **Identity Risk Service** consumes SIEM and audit signals, computes risk scores, triggers bounded agentic triage over read-only logs/entitlements, and routes containment actions (revoke session, disable account, step-up MFA) through policy-gated approval workflows.

---

## 📚 Documentation Index

| Document | Icon | Description |
| :--- | :---: | :--- |
| **[`docs/architecture/architecture.md`](docs/architecture/architecture.md)** | 🏗️ | Deep dive into every control-plane box: Guardrails, Intent Router, Context Builder, Model Gateway, Tool Runtime, Workflow Runtime, HITL/Critic, Token Propagation, the Workflow-vs-Agent Cliff, Observability, and Evals. |
| **[`docs/architecture/iam-services.md`](docs/architecture/iam-services.md)** | 🏛️ | Complete mapping of the 9 major IAM functional domains, 5 enterprise platforms, mature capabilities (CIAM, B2B, DID, ITDR, Policy-as-Code), and the 13 bounded-context IAM microservices. |
| **[`docs/architecture/request-flow-walkthrough.md`](docs/architecture/request-flow-walkthrough.md)** | 🔎 | End-to-end Mermaid sequence diagrams and step-by-step traces for all **6 Agentic IAM use cases** (Access Request, JML, Access Certification, PAM/JIT, NHI Rotation, and ITDR), plus the implemented **read-only identity query** flow and per-flow notes on what PlatformCore actually implements today. |
| **[`GLOSSARY.md`](GLOSSARY.md)** | 📖 | Domain vocabulary (Identity, Account, Entitlement, Business Role, Access Request, Provisioning, Certification, Non-Human Identity, Business Application, Accountable Owner Link) plus PlatformCore terms (Journey, Specialist Agent, Draft Plan, critics, Model Gateway, Harness Caps, Demo Service, Seed Cast). |

---

## 🗂️ Repository Structure

```text
agentic-iam/
├── .gitignore                                       # Ignores (among others) the AppHost appsettings.json that may hold the OpenRouter key
├── AgenticIam.slnx                                  # Solution: all src/ projects + PlatformCore tests
├── AGENTS.md                                        # Agent conventions (issue tracker, triage labels, domain vocabulary)
├── GLOSSARY.md                                      # Domain + PlatformCore vocabulary
├── README.md                                        # Root overview, badges, diagrams, flows & index
├── aspire.config.json                               # Aspire config pointing at the Demo AppHost (git-ignored)
├── run-demo.ps1                                     # Standalone demo launcher (one window per service/chat; -SkipChat)
├── LICENSE                                          # Repository license
├── docs/                                            # All documentation & images (start at docs/README.md)
│   ├── README.md                                    # Documentation map
│   ├── architecture/
│   │   ├── architecture.md                          # Agentic platform deep dive + implemented PlatformCore map (§6)
│   │   ├── iam-services.md                          # 9 domains, 5 platforms, 13 IAM microservices + implemented demo services (§7)
│   │   └── request-flow-walkthrough.md            # 6 reference sequence diagrams + implemented read-only query (§7)
│   ├── assets/images/
│   │   ├── agentic-iam-implementation.png           # Implemented PlatformCore architecture diagram (shown above)
│   │   ├── agentic-iam-architecture.png             # Alternate architecture diagram version
│   │   └── screenshots/                             # Live-run screenshots (Aspire, Chat, state dashboards) + console excerpt
├── src/
│   ├── AgenticIam.PlatformCore/                     # Production core library: Domain, Routing (intent router),
│   │                                                #   ContextBuilder + PolicyRag (in-memory RAG store), Specialists (6), Workflow (MAF graph),
│   │                                                #   JourneyEngine (deterministic shell), ModelGateway +
│   │                                                #   HarnessChatClient, OpenRouterChatClient, StubChatClient,
│   │                                                #   DemoServiceClient, GoldenScenarios
│   ├── AgenticIam.PlatformCore.Host/                # PlatformCore HTTP host (:5150) — journeys API, auth modes, quotas
│   ├── AgenticIam.EvalHarness/                      # Console runner for the golden scenarios (stub gateway)
│   ├── AgenticIam.Demo.Common/                      # Demo seed cast, fixed ports, /healthz + /state + CORS helpers
│   ├── AgenticIam.Demo.ServiceDefaults/             # Aspire ServiceDefaults: OpenTelemetry + /health, /alive, /metrics
│   ├── AgenticIam.Demo.AppHost/                     # Aspire AppHost launching every demo resource on fixed ports
│   ├── AgenticIam.Demo.Identity/                    # S1  Identity Service            (:5101)
│   ├── AgenticIam.Demo.Lifecycle/                   # S2  Identity Lifecycle Service  (:5102)
│   ├── AgenticIam.Demo.AppCatalog/                  # S3  Application Catalog Service (:5103)
│   ├── AgenticIam.Demo.EntitlementCatalog/          # S4  Entitlement Catalog Service (:5104)
│   ├── AgenticIam.Demo.Policy/                      # S10 Policy Engine demo service  (:5105)
│   ├── AgenticIam.Demo.AccessRequest/               # S5  Access Request Service      (:5106)
│   ├── AgenticIam.Demo.Approval/                    # S6  Approval Workflow Service   (:5107)
│   ├── AgenticIam.Demo.Provisioning/                # S7  Provisioning Orchestrator   (:5108)
│   ├── AgenticIam.Demo.Connectors/                  # S8  Connector Services (grouped AD/Entra/LDAP/SQL/Linux/REST) (:5109)
│   ├── AgenticIam.Demo.Certification/               # S9  Certification Service       (:5110)
│   ├── AgenticIam.Demo.Reconciliation/              # S11 Reconciliation Service      (:5111)
│   ├── AgenticIam.Demo.AuditRisk/                   # S12+S13 Reporting & Audit + Identity Risk (combined) (:5112)
│   ├── AgenticIam.Demo.Pam/                         # PAM Service demo                (:5113)
│   ├── AgenticIam.Demo.MachineIdentity/             # NHI / Machine Identity demo     (:5114)
│   ├── AgenticIam.Demo.Chat/                        # Blazor Server chat UI (:5160) — PlatformCore client only
│   └── AgenticIam.Demo.Dashboard/                   # Blazor Server state dashboard (:5199)
└── tests/
    └── AgenticIam.PlatformCore.Tests/               # xUnit tests: JourneyEngine, ModelGateway/harness,
                                                     #   Router/ContextBuilder/PolicyRAG, golden scenarios + tracing,
                                                     #   Host HTTP behaviour (GatewayHttpTests)
```

---

## ▶️ Run the local demo (PlatformCore + chat + 14 services + dashboard)

A runnable local stand-in for the platform: each IAM bounded context (S1–S13 + PAM/Machine Identity — S12 and S13 share one demo app, `AgenticIam.Demo.AuditRisk`, so 14 demo apps) as its own ASP.NET app on a fixed port (5101–5114) with consistent **in-memory dummy data** (restart = reset), the **PlatformCore host** (:5150) that the **Blazor chat UI** (:5160) talks to, and a **browser dashboard** (:5199) polling every demo service's `/state`.

The chat UI holds no model key and executes nothing itself: each message is `POST`ed to PlatformCore (`/api/journeys`), which runs the implemented pipeline —

```text
ingress auth/quota (PlatformCore.Host) + input guardrails in the shell (size/identity limits,
    credential redaction, prompt-injection patterns + always-on boolean LLM classifier for
    model-bound input, fail-closed on inconclusive verdicts for write paths; 403/413 on block)
  → IntentRouter.RouteAsync (typed events bypass the model; specific keywords; otherwise a Cheap-tier
    LLM classifier constrained to the JourneyPath enum, confidence ≥ 0.6, with keyword fallback)
  → ContextBuilder (in-memory RAG: entire top-k policies retrieved whole, specialist-scoped suffix)
    + DemoServiceClient live enrichment (Identity, Business Roles, Entitlement Catalog search,
      Policy evaluation for ent-* ids in the text, Application Catalog)
  → JourneyWorkflowRunner (Microsoft Agent Framework typed graph):
      specialist draft (ChatClientAgent behind ModelGateway + HarnessChatClient caps)
      → deterministic critic + output guardrails (live demo Policy Engine when wired, else the stub
        catalogue; secret-leak/false-commitment/privilege-underdeclaration checks on the draft)
      → agent critic (PolicyCritic specialist, Cheap tier, judgement only — never blocks)
      → validation executor (PlanValidator: output checks re-run + explicit-request coverage +
        entitlement/identity grounding against requested/live context + live LLM relevance judge
        vs the sanitised ask (transient, never persisted); blocks to terminal, never reaches approval)
      → approval RequestPort (manager, or iam-admin for privileged plans)
  → JourneyEngine shell (the only writer): on approval it calls DemoServiceClient, which creates
    the demo Access Request → approves it in the demo Approval Service (approvalToken) →
    executes demo Provisioning (grant) → Connectors assign/revoke; journeys are checkpointed to
    JSON after every phase (plus a MAF file checkpoint store) so an approval pause can be
    rehydrated in a new process. Leaver journeys never enter the graph at all (deterministic,
    zero model calls for typed events); read-only queries skip the approval gate.
```

Specialists return a single JSON `DraftPlan` the shell parses and schema-validates
(`DraftPlanParser` is lenient about real-model shape drift); there is **no OpenRouter tool-call
loop in the PlatformCore path** — the model proposes the draft, deterministic shell code does
all service calls and writes. If no `OPENROUTER_API_KEY` is configured, PlatformCore falls back
to the deterministic `StubChatClient`, so the whole demo still runs offline.

```powershell
dotnet tool install -g Aspire.CLI --version 17.0.2   # once
aspire run --project src\AgenticIam.Demo.AppHost\AgenticIam.Demo.AppHost.csproj
```

Aspire launches **17 resources** — the 14 demo services (:5101–:5114), PlatformCore (:5150), the dashboard (:5199) and the chat (:5160) — each on a fixed, unproxied `http` endpoint (`DEMO_PORT` env) with `/health` health checks and service-discovery references; PlatformCore waits for Identity, Application/Entitlement Catalog, Policy, Access Request, Approval, Provisioning and Connectors to be healthy, and the chat waits for PlatformCore. Aspire prints its own dashboard URL. Prerequisites: .NET 11 SDK + the Aspire CLI above — every project in the solution targets .NET 11 (the AppHost pins Aspire `17.0.2` and resolves DCP/dashboard binaries via the CLI bundle, `AspireUseCliBundle`). Both web UIs are **Blazor Server** apps, and every app (demo services, PlatformCore.Host, chat, dashboard) carries **Aspire ServiceDefaults** (`AgenticIam.Demo.ServiceDefaults`): OpenTelemetry logs/traces/metrics exported via OTLP to the Aspire dashboard when `OTEL_EXPORTER_OTLP_ENDPOINT` is injected (plus Prometheus `/metrics`), and `/health` + `/alive` health-check endpoints. Demo services additionally expose the shared conventions from `AgenticIam.Demo.Common`: `/healthz`, `/state` (polled by the dashboard), permissive demo CORS for the dashboard origin, request logging with the `X-User-Id` caller, and a fixed demo clock (`DemoNow` = 2026-12-25T12:00Z) so seeded expiries behave consistently whenever the demo runs.

The **web chat** at **http://localhost:5160**: pick the acting demo user (sent to PlatformCore as `X-User-Id`), then each message becomes a journey as described above. Journey cards show status/path/specialist, token + cost accounting, the draft plan, `planHash` and phase; writes are **approval-gated in the page** (approver choice: Bob Manager/`manager` or Carol IAM Admin/`iam-admin`, matching the required role; Approve & execute / Reject). The interaction-map pane beside the chat renders the pipeline per journey (SVG + event timeline) from the journey snapshot, including which demo services were actually touched. Put `OPENROUTER_API_KEY`, `OPENROUTER_MODEL` (and optionally `OPENROUTER_BASE_URL`, `OPENROUTER_MODEL_CHEAP`) in `src/AgenticIam.Demo.AppHost/appsettings.json` (git-ignored — it may hold a secret; never commit it) or in the shell environment: the AppHost passes the key, base URL and both models to **PlatformCore only**, and `OPENROUTER_MODEL` additionally to the chat for display — the chat UI has no key field and never sees the key. With a key set but no model, PlatformCore defaults to `openai/gpt-4o-mini`; `OPENROUTER_MODEL_CHEAP` optionally gives the Cheap tier (intent classifier, policy critic) a cheaper model than the Mid tier. Set `OPENROUTER_DEBUG=1` for truncated request/response logging from the OpenRouter client. State dashboard: **http://localhost:5199**.

Demo provisioning still requires an approval token: the demo Provisioning service validates `{accessRequestId, approvalToken}` against the Approval Service before calling Connectors, and replaying the same `{accessRequestId, approvalToken, mode}` returns the existing job (idempotent). The AuditRisk demo service provides a standalone SHA-256 **hash-chained audit log** (`POST/GET /audit/events`, `GET /audit/verify`); note PlatformCore's chat path does **not** append to it — journey evidence lives in the checkpointed journey events and OpenTelemetry traces (`AgenticIam.PlatformCore` activity source; tags carry journey/agent/tier/tokens, never prompt content). Standalone fallback without Aspire: `.\run-demo.ps1` (one window per demo service, then PlatformCore and the dashboard; chat last unless `-SkipChat`).

Try in chat (all journeys run through PlatformCore):

- *"I need read-only access to the Q4 finance warehouse"* — happy path: live catalog/policy enrichment → Access Request specialist draft → deterministic + agent critics → manager approval in the page → demo Access Request/Approval/Provisioning → grant visible in the Connectors service state + dashboard.
- *"What entitlements does Grace hold?"* — read-only query: Identity Query specialist answers from live context, completes with **no approval** and provisions nothing (the entitlements in the plan are currently-held, for display).
- *"Grant me payment approval and journal posting"* — the seeded SoD-toxic pair (`ent-payroll-approve` + `ent-journal-post`) is denied by the Policy Engine (`POL-003`; surfaced by PlatformCore as `POL-DEMO-001`) before any approval opens.
- *"Process the leaver event for Frank"* — deterministic leaver path: identity disabled in the Identity Service, grants revoked and connector accounts disabled across AD/Entra ID/LDAP/SQL/Linux/REST (no specialist draft).

The demo projects live in `src/AgenticIam.Demo.*` (shared seed/conventions in `AgenticIam.Demo.Common`, observability in `AgenticIam.Demo.ServiceDefaults`, launcher in `AgenticIam.Demo.AppHost`). PlatformCore itself is split into the `AgenticIam.PlatformCore` library and the `AgenticIam.PlatformCore.Host` HTTP host; see [docs/architecture/architecture.md](docs/architecture/architecture.md) §6 and [docs/architecture/iam-services.md](docs/architecture/iam-services.md) §7 for the implemented endpoint/service map.

### PlatformCore host API (implemented)

`AgenticIam.PlatformCore.Host` (:5150) exposes:

| Endpoint | Purpose |
| :--- | :--- |
| `GET /healthz` | `{ status, service, authMode, journeyDefinitions }` |
| `POST /api/journeys` | Start a journey (`201` + snapshot); `401` without a caller identity, `422` when unroutable, `429` when over the dual request/token quota |
| `GET /api/journeys/{journeyId}` | Journey snapshot (status, phase, path, plan, planHash, role, expiry, tokens, cost, events) |
| `POST /api/journeys/{journeyId}/approvals` | Approve (`approverRole`, optional `planHash`, optional `approverUserId`); `409` on expired/stale/single-use/role mismatch |
| `POST /api/journeys/{journeyId}/rejections` | Reject under the required role; journey ends `Rejected` with no provisioning |

Caller identity: when `Platform:Auth:Authority` is configured the host uses OIDC/JWT Bearer (`sub` claim, audience `Platform:Auth:Audience`) and requires authorization on `/api`; otherwise it runs in **dev-header mode** (`X-User-Id`, localhost demo only — the startup log warns it must never be exposed). Configuration (`appsettings.json` `Platform:*`): `CheckpointDirectory` (default `%TEMP%\agentic-iam-platform-core\checkpoints`), `ApprovalExpiryMinutes` (default 15), `RateLimitRequestsPerMinute` (default 60) and `TokenQuotaPerMinute` (default 50,000; each journey reserves 4,000 estimated tokens up front and records actual usage after).

### Tests and golden-scenario evals

```powershell
dotnet test tests\AgenticIam.PlatformCore.Tests\AgenticIam.PlatformCore.Tests.csproj
dotnet run --project src\AgenticIam.EvalHarness\AgenticIam.EvalHarness.csproj   # optional: checkpoint root path as arg
```

The xUnit suite covers the JourneyEngine lifecycle (approval pause → approve/bind/expiry/single-use → provision → verify, rejection, deterministic leaver with zero model calls, cap degradation, checkpoint resume in a fresh engine, definition-version mismatch), the ModelGateway + harness caps (retries only for idempotent reads, circuit breaker, per-journey budget, structured-output validation, per-journey/agent usage), routing/context (`RouterAndContextTests`, `PolicyRagTests` — in-memory RAG whole-policy retrieval), golden scenarios + tracing hygiene (tags never carry prompt content), and the Host over HTTP (health, 401/422/429, pause→approve→complete). `AgenticIam.EvalHarness` runs the same 7 golden scenarios (`joiner-happy-path`, `privileged-sod-block-never-reaches-approval`, `privileged-requires-iam-admin-approval`, `leaver-deterministic-zero-model-calls`, `cap-exhaustion-degrades-to-human-review`, `approval-expiry-forces-reapproval`, `checkpoint-resume-across-engine-instances`) against a fresh engine + stub gateway per scenario and exits non-zero on any failure. Real-model product evals (PE-01…PE-14 through the full pipeline): `dotnet run --project src\AgenticIam.EvalHarness -- --real [--runs N] [--case PE-xx]` — config mirrors the AppHost (`OPENROUTER_*` env, else `src/AgenticIam.EvalHarness/appsettings.json`, else the AppHost appsettings, so the demo key/model e.g. `nvidia/nemotron-3.5-super-vl:free` is picked up unchanged; verified 2026-12-28: 14/14 on nemotron). The suite also includes the eval suites (`*EvalTests.cs`: RTG/INP/DRF/POL/JUD/APR/CAP/OBS, scripted-provider + fake-demo-server backed; 84 cases incl. POL-09 for RAG policy context) — **155/155 tests pass, verified 2026-12-28**. Residual caveat: `GatewayHttpTests` still exercises the Host with its always-wired `DemoServiceClient` fixed-port fallbacks, so a concurrently running demo estate can perturb the HTTP lifecycle test; point the test factory at dead ports to isolate it fully.

---

<div align="center">

*Built for GitHub-native rendering with Markdown & Mermaid · Every state-changing IAM action stays code-enforced, identity-propagated, and auditable.*

</div>
