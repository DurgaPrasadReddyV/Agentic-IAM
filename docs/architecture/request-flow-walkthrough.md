# 🔎 End-to-End Request Flow Walkthroughs (6 Reference Use Cases + Implemented Read-Only Query)

[← Back to README](../../README.md) · [← Architecture](architecture.md) · [← IAM Services](iam-services.md)

---

Every walkthrough below traces one realistic request end-to-end through the **exact same production control plane**:

1. **Ingress Gateway & Authentication** (`OIDC`, `mTLS`, rate quotas, `AM/SSO`, MFA assurance — caller identity propagated)
2. **Input Processing & Guardrails** (deterministic limits/PII scrub + boolean classifier)
3. **Intent Routing** (Q&A vs. Action Workflow vs. Bounded Investigation)
4. **Context Builder** (identity attributes, catalogs, policies, KV prompt caching)
5. **Model Gateway** (credentials, tiered routing, token quotas, failover)
6. **LLM Proposal → Tool Runtime** (schema check, **user token propagation**, dual audit claims `sub` + `act`, sandboxed execution)
7. **Workflow Shell / Runtime (Durable Execution)** (checkpoints, tracing, sensitive-data scrub, version-pinned journeys, retries, timeouts)
8. **HITL + Critic Pipeline** (`Draft + Evidence Pack` → `Deterministic Critic` (SoD/RBAC/ABAC) → `Agent Critic` (rubric only) → `Approval (Human)` → `Deterministic Executor` → **S7 Provisioning**)
9. **Output Validation & Guardrails** (schema/policy/leak checks before release)
10. **Horizontal Observability & Audit Trail** (`trace_id`, SIEM, Reporting & Audit, eval sampling)

> **Reference vs. implemented.** The six walkthroughs below are the **reference (target) flows** through that control plane and are kept as-is. Each one now ends with an *Implemented in this repo* note describing what `AgenticIam.PlatformCore` + the demo services actually do today — including where a flow is reference-only (notably NHI rotation, §5). §7 is new: the **read-only identity query** flow that the codebase implements end-to-end (it has no separate reference walkthrough above). Component-level details (router precedence, specialist catalogue and caps, gateway, critics, approval binding, checkpointing) are in [architecture.md](architecture.md) §§3–6; the implemented demo-service surface is in [iam-services.md](iam-services.md) §7.

### Use Case Index

| # | Use Case | Stage Pattern | HITL Gate | Primary IAM Microservices |
| :-: | :--- | :--- | :--- | :--- |
| **1** | [Access Request & Provisioning](#1--access-request--provisioning) | Stage 3 Tool-Calling Workflow | Manager + App Owner | Identity, Catalogs, Policy, Access Request, Approval, Provisioning, Connectors, Audit |
| **2** | [Joiner / Mover / Leaver (JML)](#2--joiner--mover--leaver-jml-lifecycle) | Stage 0/3.5 Durable Event Workflow | Conditional (Mover delta / Exec override) | Identity Lifecycle, Identity, Policy, Provisioning, Connectors, Reconciliation, Audit |
| **3** | [Access Certification (Review)](#3--access-certification-access-review) | Stage 4 Bounded Read-Only → Stage 2 Workflow | Mandatory Certifier Sign-off | Certification, Identity, Entitlement Catalog, Risk, Provisioning, Audit |
| **4** | [Privileged Access (PAM) & JIT](#4--privileged-access-pam--just-in-time-jit) | Stage 3 Durable Workflow + Timers | Mandatory Dual Approval + Step-Up MFA | AM/SSO, Policy, Approval, PAM/Vault Connector, Provisioning, Reconciliation, Audit |
| **5** | [Machine Identity (NHI) Rotation](#5--machine-identity-nhi-credential-rotation) | Stage 3 Planner + Canary Workflow | Service Owner Approval (Prod) | App Catalog, NHI/Vault Connector, Policy, Approval, Provisioning, Reconciliation, Audit |
| **6** | [Identity Risk & Anomaly Triage (ITDR)](#6--identity-risk--anomaly-triage-itdr) | Stage 4 Bounded Read-Only → Stage 3 Containment | Auto low-risk step-up; HITL account disable | Identity Risk, Reporting & Audit, AM/SSO, Identity, Approval, Provisioning |
| **7** | [Read-Only Identity Query (implemented)](#7--read-only-identity-query-implemented) | Deterministic critic bypass → terminal answer | None (read-only) | Identity (via live enrichment), Entitlement Catalog, Policy (context only) |

---

## 1. 📝 Access Request & Provisioning

**Scenario:** Maya (Finance Analyst, `sub=maya.patel@corp`) asks: *"I need read-only access to the Snowflake `FIN_Q4_REVENUE` warehouse for quarterly close."*

```mermaid
sequenceDiagram
    autonumber
    actor User as Maya (User)
    participant AM as AM / SSO (OIDC)
    participant IG as Input Guardrails
    participant IR as Intent Router
    participant CB as Context Builder
    participant MG as Model Gateway
    participant LLM as LLM Provider
    participant TR as Tool Runtime (User JWT)
    participant PE as Policy & Catalogs
    participant WR as Workflow Runtime
    participant HITL as Approval / HITL
    participant PO as Provisioning & Connectors
    participant OV as Output Validation
    participant AUD as Audit & SIEM

    User->>AM: Request + MFA session
    AM-->>User: Short-lived JWT (sub=maya.patel, acr=mfa)
    User->>IG: Natural-language access request + JWT
    IG->>IG: Size limit, normalize, PII scrub, injection check
    IG->>IR: Clean input + verified identity
    IR-->>CB: Route = ACCESS_REQUEST_WORKFLOW
    CB->>PE: Fetch user dept, entitlement metadata, SoD rules
    CB->>MG: Build prompt (KV-cached prefix) + token budget
    MG->>LLM: Route to fast/mid tier model
    LLM-->>MG: Proposal: search_entitlements + check_sod
    TR->>TR: Validate JSON schema + AuthZ ("maya via agent")
    TR->>PE: Call with delegated JWT (sub=maya, act=iam-agent)
    PE-->>TR: ENT-882 (FIN_Q4_REVENUE_RO), Risk=Medium, SoD=PASS
    TR-->>MG: Normalized lookup result
    MG->>LLM: Draft structured access request proposal
    LLM-->>WR: Proposal: create_access_request(ENT-882, TTL=90d)
    WR->>WR: Checkpoint state + create idempotency key
    WR->>HITL: Route to Manager + App Owner Approval
    HITL-->>WR: Signed Approval (Manager + App Owner)
    WR->>PO: Dispatch Provisioning Job (approved receipt)
    PO-->>WR: Account & role granted (target_tx_id)
    WR->>OV: Validate response matches committed receipt
    OV-->>User: Confirmed grant + expiry date
    WR--)AUD: Immutable trace (sub, act, approvals, tx_id)
```

### Step-by-Step Trace
1. **Auth:** `AM/SSO` validates OIDC token, verifies `acr=mfa`, attaches tenant and user claims (`sub=maya.patel`).
2. **Input Guardrails:** Normalizes Unicode, enforces max length, redacts accidental pasted secrets, runs regex + lightweight yes/no prompt-injection classifier (no tool access).
3. **Intent Router:** Classifies request into `ACCESS_REQUEST_WORKFLOW` (mutating path, full output buffering enabled).
4. **Context Builder:** Pulls Maya's active role/org from **Identity Service**, Q4 close window rules, and **Policy Engine** RBAC/ABAC context; reuses cached system/tool prefix.
5. **Model Gateway:** Checks Maya's token quota, holds provider API keys, selects tier model, tracks cost/latency.
6. **Tool Proposal & Token Propagation:** LLM proposes `search_entitlements` and `check_sod` as JSON data. **Tool Runtime** validates schema, confirms Maya is allowed to query those catalogs via the assistant, attaches delegated JWT (`sub=maya`, `act=iam-agent`), executes read-only checks, and returns normalized results.
7. **Workflow Runtime & HITL:** Once LLM proposes `create_access_request`, **Workflow Runtime** persists state (e.g., Temporal checkpoint), creates ticket via **Access Request Service**, and pauses for **Approval Workflow Service** (Manager + Finance App Owner). If unapproved after 72h, sends reminder/times out cleanly.
8. **Provisioning (Code-Only):** Only after **signed HITL approval** does the Workflow Runtime invoke **Provisioning Orchestrator** → SQL/Snowflake **Connector Service**. The LLM never touches provisioning directly.
9. **Output Validation & Audit:** Verifies the final message accurately reflects the committed grant receipt (no premature claims, no leaked internal IDs/PII) and writes the full correlation trace to **Reporting & Audit** / SIEM.

> **Implemented in this repo:** this is the best-covered flow. Chat/HTTP → `JourneyEngine` routes to `AccessRequest` (typed `access.request`, keyword, or LLM-classifier), enriches context live via `DemoServiceClient` (identity, Business Roles, entitlement search, policy peek for `ent-*` ids, applications), then the **Access Request specialist** (Mid tier, 8-turn cap) drafts a `DraftPlan` — there is no in-graph `search_entitlements`/`check_sod` tool loop; those lookups happen deterministically during enrichment. The **deterministic critic** uses the live demo Policy Engine when wired (else the stub catalogue), the **Policy Critic** agent adds a non-blocking rubric note, and the shell pauses at the approval `RequestPort` (`manager`, or `iam-admin` if privileged; single-use, plan-hash-bound, 15-min expiry). On approval the shell executes through the demo services (Access Request → Approval token → Provisioning → Connectors), records the idempotency key `provision:{journeyId}:{planHash}`, and verifies the estate matches the plan. Evidence lands in the checkpointed journey events + traces; the demo AuditRisk hash-chained log is **not** appended to by this path.

---

## 2. 🧾 Joiner / Mover / Leaver (JML) Lifecycle

**Scenario (Leaver & Mover):** Workday emits an authoritative HR event: *"Employee `alex.kim` transferred from Engineering to Product (Mover)"* — or *"Terminated effective 17:00 UTC (Leaver)."*

```mermaid
sequenceDiagram
    autonumber
    participant HR as Workday (Authoritative HR)
    participant EDGE as Event Auth (mTLS / Signed Webhook)
    participant ILC as Identity Lifecycle Service
    participant IG as Input / Payload Guardrails
    participant WR as Workflow Runtime (Durable)
    participant PE as Policy Engine (RBAC/ABAC)
    participant CB as Context Builder
    participant MG as Model Gateway
    participant LLM as LLM (Summarizer / Delta)
    participant HITL as Manager (Mover Delta Review)
    participant PO as Provisioning & Connectors
    participant RC as Reconciliation Service
    participant AUD as Audit & SIEM

    HR->>EDGE: Signed HR event (MOVER or LEAVER)
    EDGE->>ILC: Verify mTLS + HMAC signature
    ILC->>IG: Validate schema, allowlisted fields, sanitize free-text
    IG->>WR: Start durable JML workflow (idempotency key = event_id)
    WR->>PE: Compute birthright additions & stale revocations
    alt LEAVER (Immediate Deterministic Path — Stage 0)
        WR->>PO: Disable AD/SSO, revoke OAuth tokens, lock PAM
        PO->>RC: Trigger full-target reconciliation scan
        RC-->>AUD: Confirm 0 orphaned active sessions/accounts
    else MOVER (Hybrid Stage 3.5 Path)
        CB->>MG: Pass old vs. new entitlements + transition notes
        MG->>LLM: Propose delta summary + 30-day transition keep-list
        LLM-->>WR: Structured Mover Delta Proposal
        WR->>HITL: Pause for New Manager sign-off on retained access
        HITL-->>WR: Approve keep-list / confirm revocations
        WR->>PO: Apply grants & revocations via connectors
        PO->>RC: Reconcile actual vs. expected state
        RC-->>AUD: Emit drift-free JML compliance receipt
    end
```

### Key Architectural Takeaways
- **Leaver = Stage 0 Zero-LLM Critical Path:** Termination revocation never waits on an LLM call or token budget. Deterministic code immediately disables SSO/AD, kills active sessions, revokes tokens, and triggers **Reconciliation Service**.
- **Mover = Hybrid Stage 3.5:** Deterministic **Policy Engine** computes exact birthright diffs first; the LLM runs strictly to summarize complex legacy/custom entitlements and draft a clean transition review for the manager via **HITL**.
- **Payload Guardrails:** Free-text HR notes (e.g., manager comments) are sanitized through input guardrails before reaching any model prompt to prevent indirect prompt injection.

> **Implemented in this repo:** both paths exist, with nuances. **Leaver:** a typed `hr.leaver` event bypasses the router model entirely and the shell deprovisions deterministically with **zero model calls** (identity disabled in the Identity Service; grants revoked and accounts disabled across AD/Entra ID/LDAP/SQL/Linux/REST via `DemoServiceClient`; stub-estate fallback when no demo client is wired — pinned by the `leaver-deterministic-zero-model-calls` golden scenario). A *free-text* leaver mention is "tentative": the Cheap-tier LLM classifier may confirm the route first (one classifier call), after which execution is still deterministic. **Joiner/Mover:** both route to `JoinerLifecycle` → **Lifecycle specialist** draft (Mid, 4-turn cap) → critics → generic approval gate (`manager`/`iam-admin`) → provisioning of the drafted entitlements — there is no separate mover-delta keep-list review artifact, and PlatformCore does **not** call the demo Lifecycle service (its seeded joiner/mover/leaver/contractor events and idempotent `process` endpoint are standalone demo surface). No HR webhook/signature verification is implemented; events arrive as ordinary journey requests.

---

## 3. 📋 Access Certification (Access Review)

**Scenario:** Quarterly SOX campaign opens for Engineering Manager `priya.nair@corp` with 140 user-entitlement line items to review within 14 days.

```mermaid
sequenceDiagram
    autonumber
    actor Mgr as Priya (Certifier)
    participant CERT as Certification Service
    participant WR as Workflow Runtime
    participant CB as Context Builder
    participant MG as Model Gateway
    participant LLM as Bounded Read-Only Agent (Stage 4)
    participant TR as Tool Runtime (User JWT, RO)
    participant IAM as Identity / Risk / Audit APIs
    participant OV as Output Validation
    participant PO as Provisioning Orchestrator

    CERT->>WR: Launch campaign SOX-Q4 (14-day SLA timer)
    Mgr->>CERT: Open review + ask "Highlight high-risk or unused items"
    CERT->>CB: Load scoped items + campaign rules (sub=priya)
    CB->>MG: Start Stage 4 loop (max_turns=8, token_budget=6000)
    loop Bounded Investigation (Read-Only)
        MG->>LLM: Reason over next evidence query
        LLM-->>TR: Tool proposal (last_login / risk_score / SoD / orphan check)
        TR->>TR: Schema check + verify Priya owns target review item
        TR->>IAM: Execute RO query (sub=priya, act=cert-agent)
        IAM-->>TR: Usage & anomaly facts
        TR-->>MG: Feed normalized facts back
    end
    LLM-->>OV: Structured draft table (Recommend: KEEP / REVOKE + evidence)
    OV->>OV: Verify every recommendation cites real item IDs & evidence
    OV-->>Mgr: Present triage brief (no action executed yet)
    Mgr->>WR: Submit signed HITL decisions (Keep 128, Revoke 12)
    WR->>PO: Dispatch revocation jobs for 12 approved revokes
    PO-->>CERT: Record remediation receipts + close campaign evidence
```

### Key Architectural Takeaways
- **Bounded Agent Scope:** The Stage 4 loop holds **zero write tools**. It cannot auto-certify or auto-revoke access (eliminating rubber-stamp compliance violations).
- **Grounding Check at Output Validation:** Output validation cross-checks every recommended `item_id`, last-login timestamp, and risk flag against retrieved tool outputs so the reviewer never acts on hallucinated inactivity claims.
- **Durable Remediation:** Once Priya signs off, **Workflow Runtime** reliably executes all revocations, retries transient connector failures, and feeds closed-loop evidence into **Reporting & Audit**.

> **Implemented in this repo:** PARTIAL. `CertificationCampaign` journeys run the standard drafting pipeline with the **Certification specialist** (Mid, 4-turn cap) → deterministic critic → Policy Critic → generic approval gate → shell provisioning of the drafted entitlements. There is no Stage-4 read-only investigation loop with tool calls (the specialist drafts from the assembled context in one bounded exchange), and PlatformCore does **not** read campaigns/items from, or write Keep/Revoke decisions to, the demo Certification service — that service (`GET /certification-campaigns*`, `POST /certification-items/{id}/decision`, seeded `camp-2026-q4`) is standalone demo surface. Revocation jobs and remediation receipts from the diagram are therefore reference behaviour, not current PlatformCore behaviour.

---

## 4. 🔑 Privileged Access (PAM) & Just-in-Time (JIT)

**Scenario:** SRE `dev.sharma@corp` asks: *"Give me `prod-payments-db-admin` for 2 hours to fix incident INC-9042."*

```mermaid
sequenceDiagram
    autonumber
    actor SRE as Dev (SRE)
    participant AM as AM / SSO (Step-Up MFA)
    participant IG as Input Guardrails
    participant IR as Intent Router
    participant MG as Model Gateway
    participant LLM as LLM (Request Structurer)
    participant TR as Tool Runtime
    participant PE as Policy Engine & Incident Check
    participant WR as Workflow Runtime (Durable + TTL)
    participant HITL as Dual HITL (SecOps + SRE Mgr)
    participant PAM as PAM Vault / JIT Connector
    participant RC as Reconciliation Service
    participant AUD as SIEM / Audit

    SRE->>AM: Request + verify phishing-resistant MFA (WebAuthn)
    SRE->>IG: "Need prod-payments-db-admin for 2h (INC-9042)"
    IG->>IR: Clean input → Route = PAM_JIT_PATH
    IR->>MG: Extract role, target, TTL, incident ref
    MG->>LLM: Emit structured JIT proposal JSON
    TR->>PE: Validate incident INC-9042 open + Max TTL <= 4h + user on-call
    PE-->>TR: ELIGIBLE (Requires Dual Approval + Session Recording)
    TR->>WR: Checkpoint JIT request (ttl_max=2h, record_session=true)
    WR->>HITL: Simultaneous approval request (SecOps + SRE Manager)
    HITL-->>WR: Both signed approvals received
    WR->>PAM: Provision ephemeral credential / session-recorded role
    PAM-->>SRE: Ephemeral checkout ready (expires in 2h)
    WR--)AUD: Stream live session events to SIEM
    Note over WR,PAM: Durable Timer fires at T+2h (or early check-in)
    WR->>PAM: Revoke elevation & rotate vaulted secret
    PAM->>RC: Verify zero lingering admin privilege
    RC-->>AUD: Close JIT audit record (granted, recorded, revoked, rotated)
```

### Key Architectural Takeaways
- **Hard Guardrails & Pre-Checks:** Even before paging approvers, deterministic **Policy Engine** checks verify phishing-resistant MFA, active on-call status, open incident ticket `INC-9042`, and hard max TTL caps.
- **Dual-Control HITL:** High-blast-radius PAM elevation requires **two independent human signatures** inside the durable workflow; neither an LLM nor a single requester can waive it.
- **Guaranteed Expiration:** The **Workflow Runtime** owns the `T+2h` durable timer (surviving restarts/deploys), automatically revokes access, rotates the vaulted credential, and confirms zero drift via **Reconciliation Service**.

> **Implemented in this repo:** PARTIAL — the privileged *request* path exists, the PAM/JIT machinery does not. `PrivilegedAccessRequest` (typed `access.privileged`, break-glass/privileged keywords, LLM classifier, or the `Privileged` flag) reuses the **Access Request specialist** (there is no PAM specialist); a privileged plan carrying a SoD conflict is hard-blocked by the deterministic critic (`POL-SOD-01`) before approval, and an approved privileged plan requires the **`iam-admin`** role (single approver — no dual SecOps+Manager control, no step-up MFA, incident/on-call checks, TTL caps, session recording, or T+TTL durable expiry timer in PlatformCore; pinned by `privileged-requires-iam-admin-approval`). The demo PAM service models vaulted accounts and JIT/break-glass session records with expiry (`GET/POST /pam/accounts|sessions`, `POST /pam/sessions/{id}/expire`, `POST /pam/break-glass` at :5113) as standalone surface; PlatformCore does not call it.

---

## 5. 🤖 Machine Identity (NHI) Credential Rotation

**Scenario:** Certificate/secret expiry alert fires: *"Service account `svc-billing-sync` API key expires in 72 hours (Production, Tier-1 app)."*

```mermaid
sequenceDiagram
    autonumber
    participant NHI as NHI / Vault Monitor
    participant IG as Input / Event Guardrails
    participant CB as Context Builder
    participant MG as Model Gateway
    participant LLM as LLM (Stage 3.5 Planner)
    participant TR as Tool Runtime (RO Discovery)
    participant CAT as App Catalog & Policy
    participant WR as Workflow Runtime (Canary Shell)
    participant HITL as Service Owner
    participant VAULT as PAM / Secrets / PKI Connector
    participant RC as Reconciliation Service
    participant AUD as Audit & SIEM

    NHI->>IG: Expiry event (svc-billing-sync, T-72h, Prod Tier-1)
    IG->>CB: Validate event schema + gather dependency graph
    CB->>MG: Request zero-downtime dual-secret rotation plan
    MG->>LLM: Emit structured rotation DAG (stage → deploy → verify → revoke)
    TR->>CAT: Validate owner, maintenance window, blast radius, policy
    CAT-->>TR: Owner=billing-platform-team, Canary required
    TR->>WR: Checkpoint dual-key rotation workflow
    WR->>HITL: Send impact summary + proposed window for approval
    HITL-->>WR: Approved (window 02:00 UTC)
    WR->>VAULT: Step 1: Mint secondary secret (v2) alongside active v1
    WR->>VAULT: Step 2: Roll workloads + run health/auth canary checks
    alt Canary PASS
        WR->>VAULT: Step 3: Revoke old secret (v1) after grace window
        VAULT->>RC: Confirm 100% workloads on v2, v1 dead
        RC-->>AUD: Rotation compliance receipt archived
    else Canary FAIL
        WR->>VAULT: Rollback workloads to v1, revoke faulty v2, alert Owner
        VAULT-->>AUD: Failed-rotation trace & incident ticket
    end
```

### Key Architectural Takeaways
- **Overlap & Rollback Safety:** Production NHI rotation uses **dual-credential overlap (v1 + v2)** orchestrated by the durable **Workflow Runtime** with automated canary verification and instant rollback—never a blind destructive overwrite.
- **No Raw Secret Exposure to LLMs:** Raw API keys, private certificates, and secret values **never enter the Context Builder, Model Gateway, or LLM prompt**. Tools operate strictly on opaque secret references (`secret_id`, `version`, `expiry_ts`, `fingerprint`).

> **Implemented in this repo:** REFERENCE ONLY for the agentic path — there is **no `JourneyPath` and no specialist for NHI rotation in PlatformCore** (nothing routes expiry events into a planner/canary workflow, and no dual-secret rotation, canary check, or rollback is executed). What exists is the standalone demo Machine Identity service at :5114, implementing ADR-0001's model: one Non-Human Identity per Business Application (`nhi-payroll`, `nhi-finance-wh`, `nhi-hr-portal`, `nhi-legacy-reports`), credential expiry metadata with `daysUntilExpiry` (api-key/certificate/service-account kinds; **no secret values are stored or returned**), Accountable Owner Links incl. the vacant `link-legacy-reports` surfaced by `GET /non-human-identities/orphan-risk`, and **draft** rotation plans (`POST /non-human-identities/{id}/rotation-plans` — explicitly no rotation is performed). The diagram above remains the target design for a future NHI journey.

---

## 6. 🚨 Identity Risk & Anomaly Triage (ITDR)

**Scenario:** **Identity Risk Service** raises a High-Severity alert: *"Impossible travel + OAuth app consent grant + attempted export on `finance.vp@corp`."*

```mermaid
sequenceDiagram
    autonumber
    participant SIEM as SIEM / Identity Risk Service
    participant IG as Event Guardrails
    participant CB as Context Builder
    participant MG as Model Gateway
    participant LLM as Bounded Read-Only Agent (Stage 4)
    participant TR as Tool Runtime (Scoped SecOps RO)
    participant IAM as Logs / SSO / Identity / Entitlement APIs
    participant WR as Workflow Runtime
    participant AM as AM / SSO (Adaptive Auth)
    participant HITL as SecOps Analyst (HITL)
    participant PO as Provisioning Orchestrator
    participant OV as Output Validation
    participant AUD as Audit & SIEM

    SIEM->>IG: High-severity ITDR alert (score=92/100)
    IG->>CB: Sanitize log fields (guard against prompt injection in User-Agent/notes!)
    CB->>MG: Start Stage 4 triage (max_turns=10, token_budget=8000)
    loop Bounded Forensic Triage (Read-Only)
        MG->>LLM: Decide next investigative pivot
        LLM-->>TR: Tool call (sign-in logs / OAuth grant / travel / peer baseline)
        TR->>IAM: Execute RO query (service_principal=itdr-triage-ro)
        IAM-->>TR: Redacted evidence bundle
        TR-->>MG: Feed evidence back
    end
    LLM-->>OV: Triage verdict + confidence + proposed containment actions
    OV->>OV: Validate cited log IDs & strip raw secrets/tokens
    OV->>WR: Submit containment proposal
    WR->>AM: Policy-permitted low-impact action: Require Step-Up MFA + flag session
    WR->>HITL: Pause high-impact actions (Disable Account / Revoke All OAuth Grants)
    HITL-->>WR: Analyst confirms TRUE POSITIVE → Approve containment
    WR->>PO: Disable compromised token/app grant + lock account pending reset
    PO-->>AUD: Full incident timeline + LLM trace + containment receipt
```

### Key Architectural Takeaways
- **Indirect Prompt Injection Defense:** Attackers frequently embed malicious strings inside HTTP `User-Agent` headers, OAuth app names, or ticket text. Input guardrails sanitize untrusted telemetry fields, and the triage agent has **strictly read-only tools**.
- **Risk-Tiered Containment:** Low-blast-radius reversible steps permitted by **Policy Engine** (e.g., adaptive MFA challenge) may execute immediately, while account disablement or org-wide OAuth revocation pauses for **SecOps HITL confirmation**.
- **Trace-Level Forensics:** Because Stage 4 trajectories vary per incident, every reasoning step, tool output, model version, and analyst decision is persisted in **Reporting & Audit** for post-incident review and offline **evals** expansion.

> **Implemented in this repo:** PARTIAL. `RiskTriage` routes to the read-only **Risk specialist** (Mid, 3-turn cap, "you never execute writes") over the assembled context — there is no SIEM ingestion, no bounded tool-calling investigation loop, and no log sanitization stage in code. Unlike a pure read-only query, a Risk draft still passes the **deterministic critic** (stub catalogue, or live Policy Engine when wired — unknown/SoD-conflicting entitlements block with `POL-SOD-01`/`POL-CATALOG-01`/`POL-DEMO-001`) and then the generic approval gate; there is no risk-tiered auto step-up-MFA action and no SecOps containment executor. The demo AuditRisk service's risk scores (`GET /risk/high-risk`, `GET /risk/{identityId}` — Carol seeded at 80) and hash-chained audit log are standalone surface that PlatformCore does not call.

---

## 7. ❓ Read-Only Identity Query (implemented)

**Scenario:** *"What entitlements does Grace hold?"* — a question about existing facts, not a change request. This flow is implemented end-to-end in PlatformCore and is the one path that deliberately **skips both policy gating and human approval**.

```mermaid
sequenceDiagram
    autonumber
    actor User as Caller (chat / API)
    participant HOST as PlatformCore.Host (ingress)
    participant IR as Intent Router
    participant CB as Context Builder + DemoServiceClient
    participant WF as MAF Workflow (JourneyWorkflowRunner)
    participant SPEC as Identity Query Specialist (Mid)
    participant DC as Deterministic Critic
    participant SHELL as JourneyEngine Shell

    User->>HOST: POST /api/journeys { text, identityId } + X-User-Id / OIDC sub
    HOST->>HOST: Auth + dual quotas (requests/min, tokens/min)
    HOST->>IR: RouteAsync
    IR-->>SHELL: ReadOnlyQuery → IdentityQuery specialist<br/>(typed identity.query, read-only keywords, or LLM classifier)
    SHELL->>CB: Build scoped context + live enrichment<br/>(target identity + Business Roles from Identity Service)
    CB-->>WF: Specialist prompt (stable prefix + identity/question suffix + enrichment)
    WF->>SPEC: Draft answer as JSON DraftPlan<br/>(entitlements = currently held, for display — not a proposal)
    SPEC-->>DC: DraftPlan
    DC-->>WF: PASS with ReadOnly=true (policy evaluation bypassed)
    WF-->>SHELL: Terminal outcome (no approval RequestPort)
    SHELL-->>User: Completed snapshot (answer in plan.summary; nothing provisioned)
```

### Key Architectural Takeaways
- **Terminal without approval:** the deterministic-critic executor marks `IdentityQuery` drafts `ReadOnly` and PASSes them straight to the terminal sink; the shell completes the journey with no `ApprovalRecord` and no provisioning (the snapshot's provisioned list stays empty).
- **Display-only entitlements:** the specialist instruction lists *currently-held* entitlement ids so the answer can show them; because the critic bypasses policy and the shell never executes the plan, those ids are never treated as a grant proposal.
- **Grounded by live context, capped like every specialist:** the Identity Query specialist (Mid tier, 3 turns / 8,000 tokens / 5 min) answers from the specialist-scoped suffix plus `DemoServiceClient` enrichment (target identity + Business Roles), still under harness caps and the per-journey token budget; cap exhaustion degrades to human review with no write, exactly like the drafting paths.
- **Routing precision matters:** read-only phrasings (*"what entitlements does …"*, *"who is …"*) are high-precision keywords that route without a model call; ambiguous phrasings go to the Cheap-tier enum classifier (confidence ≥ 0.6) with keyword fallback.

---

## Cross-Cutting Control Checklist

Before deploying any of the six flows to production, verify:

- [ ] **No direct LLM-to-target calls** — every write passes through Proposal → Schema Check → Policy Engine → Workflow Runtime → Provisioning Orchestrator → Connector.
- [ ] **Delegated identity (`sub` + `act`)** enforced end-to-end on user-initiated calls; opaque secret refs only for NHI.
- [ ] **Zero raw model keys** outside **Model Gateway**; token quotas & fallback models configured.
- [ ] **Hard bounds** (`max_turns`, `token_budget`, timeout, read-only tool allowlist) on every Stage 4 node.
- [ ] **Idempotency keys** and compensating actions on every durable Workflow Runtime mutation.
- [ ] **Offline eval dataset** covering prompt injection (direct & indirect), SoD denials, false-commitment traps, and malformed JSON recovery.

**Implementation status in this repo (against the checklist above):** implemented — input guardrails in the shell before routing/model calls (size/identity limits, credential redaction, deterministic prompt-injection patterns, plus always-on Cheap-tier LLM screening of every model-bound input — typed leaver exempt as the only zero-model path, inconclusive verdicts fail closed except on read-only queries, stub/offline mode deterministic-only; Host maps blocks to `403`/`413`) output guardrails at the deterministic-critic stage (schema sanity, secret-leak and false-commitment scans, privilege under-declaration) plus a dedicated validation stage (`validation-executor`/`PlanValidator`: re-validation, explicit-request coverage on access paths, entitlement/identity grounding against request + live context, a live-mode LLM relevance judge comparing the sanitised ask with the plan — mismatch needs a confirming second verdict at ≥0.8 confidence, inconclusive verdicts fail closed only for privileged plans — and a final pre-release re-check of read-only answers; see [architecture.md](architecture.md) §§3.1/3.9); proposal→schema-validation→deterministic policy→critics→approval→shell-executor→provisioning with no LLM-to-target calls; plan-hash-bound single-use approvals; harness caps + per-journey token budget + gateway circuit breaker; checkpointed journeys with idempotent provisioning keys; golden-scenario evals (7 scenarios, stub-gateway deterministic). Partial — delegated identity exists only as the Host caller identity (`sub`/`X-User-Id` → `CallerIdentity`) with demo-service approval-token checks downstream (no `act` claim propagation, no user-JWT forwarding into demo services); certification/PAM/risk flows route through the generic drafting pipeline without their reference-specific machinery (dual control, TTL timers, SIEM triage loops); credential redaction covers credential-shaped patterns, while general PII handling relies on NOT sending directory identifiers to models as secrets (names/emails/entitlement ids are the governed IAM data, never redacted) and on traces never carrying prompt content. Not implemented — a streaming output guardrail (drafts are buffered), a Tool Runtime/Sandbox service (specialists receive no tools), NHI rotation journeys, appending journey events to the AuditRisk hash-chained log, and production OIDC/mTLS termination beyond the Host's optional JWT Bearer mode. Treat unchecked items as pre-production work, not current guarantees.

[← Back to README](../../README.md) · [Architecture](architecture.md) · [IAM Services](iam-services.md)