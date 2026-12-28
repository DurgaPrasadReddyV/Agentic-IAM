# 🏛️ Enterprise IAM Domains, Platforms & 13 Microservices

[← Back to README](../../README.md) · [← Architecture](architecture.md) · [Request Walkthroughs →](request-flow-walkthrough.md)

---

## 1. The Nine Major Enterprise IAM Functional Domains

Enterprise IAM governs the complete lifecycle of digital identities and controls access to enterprise resources—extending far beyond Active Directory, user provisioning, and login.

| # | Functional Domain | Core Responsibilities |
| :-: | :--- | :--- |
| **1** | **Identity Lifecycle Management (IGA)** | Joiner/Mover/Leaver (JML), onboarding & termination, identity creation/modification, org hierarchy sync, correlation & reconciliation, contractors/vendors/service accounts. |
| **2** | **Access Request Management** | Access request portal, manager & app-owner approvals, multi-level approval workflows, emergency access requests, modification/revocation, approval delegation. |
| **3** | **Access Provisioning & Deprovisioning** | AD account provisioning, group memberships, app role assignments, database access, Linux/Unix accounts, automated deprovisioning, provisioning reconciliation. |
| **4** | **Access Governance & Administration** | RBAC, ABAC, role mining & role engineering, entitlement management, least privilege enforcement, Segregation of Duties (SoD), access policy management. |
| **5** | **Access Certification / Access Reviews** | Manager & app-owner certifications, entitlement reviews, privileged access reviews, orphaned account detection, certification campaigns, remediation tracking. |
| **6** | **Authentication & Single Sign-On (SSO)** | SSO, MFA, passwordless auth, federation (SAML, OAuth 2.0, OIDC), adaptive & risk-based authentication. |
| **7** | **Privileged Access Management (PAM)** | Privileged account discovery, password vaulting, credential rotation, Just-in-Time (JIT) access, session monitoring/recording, break-glass access, privileged elevation. |
| **8** | **Non-Human Identity (NHI) Management** | Service accounts, application identities, API keys & secrets, certificates & PKI, workload identities, managed identities, automated credential rotation. |
| **9** | **Identity Security, Audit & Compliance** | Identity audit trails, access violation detection, anomalous access detection, regulatory compliance reporting, identity risk scoring, audit evidence collection, SIEM integration. |

---

## 2. End-to-End Enterprise Lifecycle Chain

```mermaid
flowchart LR
    HR["🏢 HR System<br/>(Hire / Transfer / Exit)"] --> ILM["1. Identity Lifecycle<br/>(Create / Update ID)"]
    ILM --> GOV["2. Access Governance<br/>(RBAC / ABAC / SoD)"]
    GOV --> REQ["3. Access Request<br/>& Approval"]
    REQ --> PROV["4. Provisioning<br/>Engine"]
    PROV --> SSO["5. Authentication<br/>& SSO"]
    SSO --> CERT["6. Certification<br/>& Monitoring"]
    CERT -.->|"Revoke / Remediate"| PROV
```

---

## 3. Five-Platform Enterprise Capability Classification

For architectural planning, the nine domains organize into **five major platforms** plus cross-cutting capabilities:

| Platform | Primary Responsibilities | Key Interaction with Agentic Control Plane |
| :--- | :--- | :--- |
| **Identity Governance (IGA)** | Lifecycle, requests, approvals, certification, RBAC/ABAC | Central business platform; primary source of entitlements, workflows, and policies. |
| **Access Management (AM)** | SSO, MFA, federation, adaptive authentication | Supplies verified caller tokens (`OIDC`/`JWT`) and enforces step-up MFA on high-risk actions. |
| **Privileged Access Management (PAM)** | Admin accounts, vaulting, rotation, JIT, break-glass | Exposed solely through tightly gated HITL proposals with hard TTLs and session recording. |
| **Directory Services** | AD, LDAP, enterprise identity directories | Target system manipulated strictly via **Provisioning Orchestrator** + **Connector Services**. |
| **Machine Identity Management** | Service accounts, secrets, certificates/PKI, workload IDs | Governed for ownership, expiry tracking, blast-radius analysis, and automated rotation. |

**Cross-Cutting Capabilities:** Security analytics, policy management, audit/compliance reporting, and integration connectors span all five platforms.

---

## 4. Additional Capabilities in Mature Enterprises

| Capability | Purpose |
| :--- | :--- |
| **Customer IAM (CIAM)** | Customer registration, login, consent management, and external identity federation. |
| **B2B IAM** | Partner, supplier, and external workforce identity governance. |
| **Decentralized Identity** | Verifiable credentials and decentralized identifiers (DIDs). |
| **Identity Threat Detection & Response (ITDR)** | Detects active identity-based attacks and coordinates containment. |
| **Entitlement Intelligence** | Surfaces excessive, unused, and anomalous permissions for least-privilege cleanup. |
| **Identity Data Governance** | Identity data quality, authoritative source precedence, and reconciliation hygiene. |
| **Policy-as-Code** | Version-controlled, testable, automated access policy evaluation and enforcement. |

---

## 5. Decomposition into 13 Bounded-Context IAM Microservices

> **Critical Architectural Boundary:** *Access Request*, *Approval*, *Provisioning*, and *Certification* must remain **separate business capabilities / bounded contexts**, even if an enterprise starts with them inside a single suite.

| # | Microservice / Bounded Context | Primary Responsibility | Tool Mode in Agentic Layer |
| :-: | :--- | :--- | :--- |
| **S1** | **Identity Service** | Canonical identity records, authoritative attributes, status, org hierarchy links | `READ` (lookup/attributes) · `WRITE` (workflow-only JML) |
| **S2** | **Identity Lifecycle Service** | Orchestrates Joiner, Mover, Leaver events from HR and contractor feeds | `READ` (event status) · `WRITE` (durable JML workflow) |
| **S3** | **Application Catalog Service** | Application onboarding, metadata, risk tier, app-owner mapping | `READ` (discovery & owner lookup) |
| **S4** | **Entitlement Catalog Service** | Roles, permissions, groups, entitlements, descriptions, sensitivity tags | `READ` (semantic search & recommendation grounding) |
| **S5** | **Access Request Service** | Creates, tracks, modifies, and cancels structured access requests | `WRITE` (proposal-validated ticket creation) |
| **S6** | **Approval Workflow Service** | Multi-level approval routing, delegation, reminders, escalations, signed decisions | `WRITE` (triggers durable HITL wait state) |
| **S7** | **Provisioning Orchestrator** | Translates approved entitlements into idempotent grant/revoke jobs & rollbacks | `WRITE` (**Never called directly by LLM**; workflow-only after approval) |
| **S8** | **Connector Services** | Adapter layer for AD, LDAP, SQL/DB, REST/SaaS, Linux/Unix, PAM, PKI targets | `INTERNAL` (invoked only by Provisioning/Reconciliation) |
| **S9** | **Certification Service** | Access review campaigns, reviewer worklists, sign-off tracking, remediation triggers | `READ` (campaign status) · `WRITE` (draft recommendations only) |
| **S10** | **Policy Engine** | Evaluates RBAC, ABAC, Segregation of Duties (SoD), least privilege, policy-as-code | `READ` (deterministic allow/deny/conflict checks) |
| **S11** | **Reconciliation Service** | Compares actual target-system state vs. expected IAM state; flags drift & orphans | `READ` (drift findings) · `WRITE` (remediation proposal) |
| **S12** | **Reporting & Audit Service** | Immutable audit trails, compliance evidence packs, operational metrics, SIEM feed | `APPEND` (every control-plane & IAM event) · `READ` (evidence queries) |
| **S13** | **Identity Risk Service** | Anomaly detection, risk scoring, ITDR alerts, behavioral signals | `READ` (signals/scores) · `WRITE` (step-up/containment proposal) |
| **+** | **PAM + NHI Services** | Privileged vaulting, JIT elevation, service accounts, secret & cert rotation | `READ` (metadata/expiry only) · `WRITE` (HITL-gated executor only) |

### Connector & Target System Mapping

```mermaid
flowchart TB
    subgraph Orchestration["Provisioning & Sync Core"]
        PO["Provisioning Orchestrator"]
        RC["Reconciliation Service"]
    end

    subgraph Connectors["Connector Services (Adapter Layer)"]
        C1["AD Connector — LDAP<br/>(Account Writes via LDAP)"]
        C2["Entra Connector<br/>(Read-Only Sync)"]
        C3["SQL Connector<br/>(Per-Database Scope)"]
        C4["Linux Connector<br/>(Per-Host Scope)"]
        C5["REST / SaaS Connector<br/>(Per-Application Scope)"]
    end

    subgraph Targets["Enterprise Target Systems"]
        T1["Active Directory (Accounts)"]
        T2["Entra ID (Cloud Identities, RO Sync)"]
        T3["SQL Databases (App Data Stores)"]
        T4["Linux / Unix Hosts (Servers)"]
        T5["SaaS Applications (Business Apps)"]
    end

    PO --> C1 & C2 & C3 & C4 & C5
    RC -.->|"Verify Actual vs Expected"| C1 & C2 & C3 & C4 & C5
    C1 --> T1
    C2 --> T2
    C3 --> T3
    C4 --> T4
    C5 --> T5
```

---

> **Diagram Reference Convention:** In the architecture diagram (`docs/assets/images/agentic-iam-architecture.png`), **Active Directory** handles account writes via the **AD Connector (LDAP)**, while **Entra ID** is configured as **read-only sync**. Vaulted credentials and secrets remain scoped inside the external **Vault** paired with **PAM + NHI**. (In the demo Connectors service, Entra ID accounts are seeded with one `syncLagging` flag — `entra-frank` — to model the read-only-sync lag; see §7.)

## 6. Guardrails on Microservice Exposure to Agents

1. **Zero Direct Connector Access:** The LLM never invokes AD, LDAP, SQL, Linux, or PAM APIs directly—every mutation routes through **Access Request → Approval Workflow → Provisioning Orchestrator → Connector Services**.
2. **Read vs. Write Separation:** Investigation agents only hold read-only tool registrations against **Identity**, **Entitlement Catalog**, **Policy Engine**, **Reconciliation**, **Reporting & Audit**, and **Identity Risk**.
3. **Authoritative Policy Over Model Opinion:** Even if an LLM reasons that a request *"seems low risk,"* a **DENY** or **SoD Conflict** returned by the deterministic **Policy Engine** cannot be overridden by the model.
4. **Reconciliation as Closed-Loop Truth:** Provisioning success responses are verified asynchronously by **Reconciliation Service** to eliminate silent drift or partial connector failures.

---

## 7. Implemented Demo Services (this repo)

The table in §5 is the target decomposition. The runnable local stand-ins live under `src/AgenticIam.Demo.*`: **14 demo apps** (S12 Reporting & Audit and S13 Identity Risk share one app, `AgenticIam.Demo.AuditRisk`; PAM and Machine Identity are separate apps), each on a fixed port, each seeding its **own copy** of the shared Seed Cast (`AgenticIam.Demo.Common/SeedCast.cs` — same ids in every process; mutations are per-process unless made over HTTP, and a restart fully resets state). Every demo app exposes the shared conventions from `DemoWeb`: `GET /healthz`, `GET /state` (polled by the dashboard at :5199), permissive demo CORS, `X-User-Id` caller logging, and the fixed demo clock `DemoNow = 2026-12-25T12:00Z`; plus Aspire ServiceDefaults (`/health`, `/alive`, `/metrics`, OpenTelemetry). PlatformCore itself (`AgenticIam.PlatformCore.Host`, :5150), the Blazor chat (:5160), the dashboard (:5199) and the Aspire AppHost are **not** IAM microservices — they are the agentic shell and its launcher around them (see [architecture.md](architecture.md) §6).

| # | Demo service (project) | Port | Implemented endpoints (beyond `/healthz`, `/state`) |
| :--- | :--- | :--- | :--- |
| **S1** | Identity Service (`AgenticIam.Demo.Identity`) | 5101 | `GET /identities`, `GET /identities/{id}`, `GET /identities/{id}/accounts`, `GET /identities/{id}/roles`; `POST /identities`, `POST /identities/{id}/disable`, `POST /identities/{id}/enable` |
| **S2** | Identity Lifecycle Service (`…Demo.Lifecycle`) | 5102 | `GET /lifecycle-events`, `GET /lifecycle-events/{id}`, `POST /lifecycle-events/{id}/process` (idempotent; returns expected changes for the caller to realise — PlatformCore does not call this service) |
| **S3** | Application Catalog Service (`…Demo.AppCatalog`) | 5103 | `GET /applications`, `GET /applications/{id}`; `POST /applications`, `POST /applications/{id}/retire` |
| **S4** | Entitlement Catalog Service (`…Demo.EntitlementCatalog`) | 5104 | `GET /entitlements?q=`, `GET /entitlements/{id}`, `GET /business-roles`, `GET /business-roles/{id}` (role + expanded entitlements); `POST /entitlements` |
| **S10** | Policy Engine (`…Demo.Policy`) | 5105 | `GET /policy/rules` (POL-001…POL-005); `POST /policy/evaluate` — deny for unknown/disabled/departed identity, contractor past end date, unknown entitlement/Business Role, and the seeded SoD pair `POL-003` (`ent-payroll-approve` + `ent-journal-post`, checked against requested ∪ held-via-roles) |
| **S5** | Access Request Service (`…Demo.AccessRequest`) | 5106 | `GET /access-requests`, `GET /access-requests/{id}`; `POST /access-requests` (auto-creates a pending Approval over HTTP), `POST /access-requests/{id}/cancel`, `POST /access-requests/{id}/status` (internal, called by Approval) |
| **S6** | Approval Workflow Service (`…Demo.Approval`) | 5107 | `GET /approvals?status=`, `GET /approvals/{id}`; `POST /approvals`, `POST /approvals/{id}/approve` (role-checked, single-use, expiry-checked; returns `approvalToken` and flips the Access Request status over HTTP), `POST /approvals/{id}/reject` |
| **S7** | Provisioning Orchestrator (`…Demo.Provisioning`) | 5108 | `GET /provisioning/jobs`, `GET /provisioning/jobs/{jobId}`; `POST /provisioning/execute` — validates `{accessRequestId, approvalToken}` against the Approval Service, expands Business Roles, then calls Connectors assign/revoke per entitlement; replaying the same `{accessRequestId, approvalToken, mode}` returns the existing job |
| **S8** | Connector Services (`…Demo.Connectors`) | 5109 | `GET /connectors` (per-type summary incl. `syncLagging`), `GET/POST /connectors/{type}/accounts`, `POST /connectors/{type}/accounts/{accountId}/disable`, `GET /connectors/{type}/grants`, `POST /connectors/{type}/assign`, `POST /connectors/{type}/revoke` for `{type}` ∈ AD, Entra ID, LDAP, SQL, Linux, REST (idempotent assign); mock feeds `GET /mock-hr/events`, `GET /mock-app-lifecycle/events`, `GET /mock-vault/credentials` |
| **S9** | Certification Service (`…Demo.Certification`) | 5110 | `GET /certification-campaigns`, `GET /certification-campaigns/{id}/items`, `GET /certification-items/{id}`, `POST /certification-items/{id}/decision` (certify/revoke) |
| **S11** | Reconciliation Service (`…Demo.Reconciliation`) | 5111 | `GET /reconciliation/findings`, `GET /reconciliation/runs`, `POST /reconciliation/runs` — recomputes over HTTP from live Connector estates vs expected grants: `orphan-account`, `missing-grant`, `extra-grant` |
| **S12+S13** | Reporting & Audit + Identity Risk (`…Demo.AuditRisk`) | 5112 | `POST/GET /audit/events` (SHA-256 hash-chained, `tail` query), `GET /audit/verify` (chain integrity); `GET /risk/high-risk` (score ≥ 70), `GET /risk/{identityId}` |
| **PAM** | PAM Service (`…Demo.Pam`) | 5113 | `GET /pam/accounts`, `GET /pam/sessions`; `POST /pam/sessions` (JIT), `POST /pam/sessions/{id}/expire`, `POST /pam/break-glass` — vaulted-account/session metadata only, no secrets |
| **NHI** | Machine Identity Service (`…Demo.MachineIdentity`) | 5114 | `GET /non-human-identities` (with `daysUntilExpiry`), `GET /non-human-identities/orphan-risk` (vacant Accountable Owner Links), `GET /non-human-identities/{id}`; `GET/POST /owner-links` (fills a vacant link or creates one); `POST /non-human-identities/{id}/rotation-plans` (draft only — no credential is actually rotated) |

**Seed Cast** (`SeedCast.Create()`, identical ids in every process): **7 identities** — `id-bob` Bob Manager, `id-alice` Alice Employee, `id-carol` Carol IAM Admin, `id-dave` Dave App Owner, `id-grace` Grace Analyst, `id-erin` Erin Contractor (engagement ended 2026-12-01), `id-frank` Frank Leaver (departing) — with AD/Entra/LDAP/SQL/Linux/REST accounts, **4 applications** (`app-payroll`, `app-finance-wh`, `app-hr-portal`, retiring `app-legacy-reports`), **7 entitlements** (incl. the SoD-toxic `ent-payroll-approve`/`ent-journal-post` pair and privileged `ent-linux-admin`, `ent-payroll-admin`), **4 Business Roles** with per-system realisations, seeded access requests/approvals/lifecycle events, a Q4 certification campaign (`camp-2026-q4`, 4 items), 3 risk scores (Carol 80 high-risk), 3 vaulted PAM accounts + JIT/break-glass sessions, **4 Non-Human Identities** (one per Business Application per ADR-0001, incl. `nhi-legacy-reports` with a **vacant** owner link), connector accounts/grants, the expected-grant set for reconciliation drift (Alice missing `ent-payroll-read` on REST; Frank's Linux sudo is an extra grant; Frank's still-active accounts are orphans), and mock HR / app-lifecycle / vault feeds.

**Cross-service wiring that is actually implemented:** Access Request → Approval (auto-create on request creation), Approval → Access Request (status flip on approve/reject), Provisioning → Approval + Access Request (token/request validation) and → Connectors (assign/revoke), Reconciliation → Connectors (live estate walk), and PlatformCore's `DemoServiceClient` → Identity/Entitlement Catalog/Application Catalog (enrichment), Policy (live evaluation), Access Request+Approval+Provisioning (approved-plan execution) and Identity+Connectors (leaver deprovisioning). Everything else (Lifecycle, Certification, Reconciliation, AuditRisk, PAM, MachineIdentity as *called from PlatformCore*) is standalone demo surface today — see the per-flow "Implemented in this repo" notes in [request-flow-walkthrough.md](request-flow-walkthrough.md).

[← Back to README](../../README.md) · [Next: Request flow Stages →](request-flow-walkthrough.md)
