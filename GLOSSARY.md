# Agentic IAM

The enterprise identity and access management domain: who identities are, what access they should have, who approved it, and evidence that the right access was actually granted and later removed.

## Language

**Identity**:
One person as known to the enterprise — created from the HR source, surviving department changes and job moves. An **Identity** holds many **Accounts**.
_Avoid_: user, account (when meaning the person)

**Account**:
A login object for an **Identity** in exactly one **Connected System** — an AD user, a synced Entra ID object, a Linux account, a SQL login. Disabling a person disables their **Accounts**; the **Identity** record remains for audit.
_Avoid_: identity (when meaning the per-system login object)

**Connected System**:
Any system holding **Accounts** or **Entitlements** that a **Connector** can operate — AD, Entra ID, LDAP, a SQL database, a Linux host, a SaaS application. AD is the **System of Record**; Entra ID is a synced projection of it.
_Avoid_: target, endpoint

**System of Record**:
The authoritative source for an **Identity** and its lifecycle facts. In this enterprise AD is the system of record; Entra ID receives a one-way sync from AD for cloud resources and is never written directly.
_Avoid_: source system (too vague), master

**Entitlement**:
A single permission inside one **Connected System** — one right to do one thing in one application or database. **Accounts** hold entitlements, granted via **Business Roles** or directly by approved **Access Request**.
_Avoid_: permission (a synonym worth keeping only inside vendor APIs), access (when meaning one grant)

**Business Role**:
A named bundle of **Entitlements** matching a job function ("Payroll Clerk"), assigned to **Identities** rather than to systems. Connectors realize a role's entitlements per system — as AD group memberships, app roles, or SQL grants. AD groups themselves are realizations, not **Business Roles**.
_Avoid_: group (when meaning the business concept), job title

**Access Request**:
A justified ask for **Entitlements** (directly or via a **Business Role**), made by or on behalf of an **Identity**, approved through the manager and entitlement-owner chain, then fulfilled by **Provisioning**. Privileged entitlements carry mandatory expiry.
_Avoid_: ticket (the workflow record of a request, not the request itself)

**Provisioning**:
The approved execution that creates, modifies, or removes **Accounts** and **Entitlements** in **Connected Systems**, plus its reverse on expiry or departure (**Deprovisioning**). Reconciliation compares what provisioning intended against what each system actually holds.
_Avoid_: fulfillment (acceptable for the request's outcome, not the execution)

**Certification**:
A periodic, evidence-backed confirmation by managers and entitlement owners that an **Identity** still needs its **Accounts** and **Entitlements**; unconfirmed access is remediated (revoked), and **Accounts** belonging to departed identities are orphans.
_Avoid_: review (reserve "review" for ad-hoc examination; certification is the campaign)

**Non-Human Identity**:
The identity of one **Business Application** (or workload) — a single, durable stand-in that owns every service account, API key, and certificate the application uses, for the application's whole life. It is not a person and never becomes one.
_Avoid_: service account (that is one **Account** owned by a **Non-Human Identity**), bot, machine user

**Business Application**:
An application or workload as the enterprise catalogues it, bound one-to-one to a **Non-Human Identity**. Its lifecycle — onboarding, changes, retirement — is governed by the enterprise's external application lifecycle management system; the Application Catalog consumes that system's events and adheres to the resulting state, never originating lifecycle decisions itself. When retirement arrives, its **Non-Human Identity** is retired and its **Accounts** disabled. People coming and going never retire it.
_Avoid_: app (fine in prose; use the full term in domain records)

**Accountable Owner Link**:
The recorded link from a human **Identity** to a **Non-Human Identity** making that human accountable for the application's machine access. Human moves and departures update links; the **Non-Human Identity** and its **Accounts** are untouched. A **Non-Human Identity** with no current link is an orphan-risk exception.
_Avoid_: owner tag (the link is a managed relationship with history, not a label on each account)

**Journey**:
One end-to-end, checkpointed execution of an IAM intent in PlatformCore — from routing, through drafting and criticism, to approval, provisioning and verification — pinned to a versioned journey definition. Its `JourneyPath` is one of `JoinerLifecycle`, `AccessRequest`, `PrivilegedAccessRequest`, `LeaverDeprovisioning`, `CertificationCampaign`, `RiskTriage`, or `ReadOnlyQuery`; the deterministic shell (`JourneyEngine`) owns its state and is the only writer.
_Avoid_: session (a chat session may contain many journeys), workflow run (the MAF drafting graph inside a journey, not the journey itself)

**Specialist Agent**:
The single bounded LLM drafter a journey routes to — Lifecycle, Access Request, Certification, Risk (read-only), or Identity Query (read-only) — plus the Policy Critic, which reviews drafts as the agent critic. A specialist only proposes a **Draft Plan** as JSON; it holds no tools and never executes a write. Privileged requests reuse the Access Request specialist; there is no PAM or Machine Identity specialist.
_Avoid_: bot, assistant (when meaning the routed specialist), subagent (fine for the Policy Critic hop, but the catalogue term is Specialist Agent)

**Draft Plan**:
The structured JSON proposal a **Specialist Agent** returns for one **Journey** — target identity, entitlements, privileged/SoD flags, a one-line summary, and a completeness marker — schema-validated by code before any critic or approver sees it. Approvals bind to its SHA-256 hash; a changed plan is a new plan requiring re-approval.
_Avoid_: ticket (the demo Access Request record created from an approved plan), answer (only for read-only query plans, whose entitlements list currently-held access for display)

**Deterministic Critic**:
The code-enforced policy gate that evaluates every **Draft Plan** before the agent critic or any approver: hard SoD blocks and unknown-entitlement blocks (stub catalogue, or the live Policy Engine's allow/deny when wired). It cannot be overridden by any model, and a blocked plan never opens an approval. Read-only queries bypass it by design.
_Avoid_: policy check (too vague — reserve the name for this gate), agent critic (the rubric-only LLM review that runs after it and never blocks)

**Model Gateway**:
The single proxy in front of every model provider in PlatformCore, holding provider keys centrally: per-role Cheap/Mid tier routing, retries for idempotent reads only, circuit breakers, structured-output validation, and per-journey/per-agent token and cost accounting against the per-journey token budget. Runs on OpenRouter when configured, else on the deterministic stub provider.
_Avoid_: LLM client (the stub and OpenRouter implementations behind the gateway), router (that is the Intent Router, which picks the journey path)

**Harness Caps**:
The hard, code-enforced limits on a **Specialist Agent**'s model calls within a journey — max turns, max tokens, max tool calls, wall-clock, and the shared per-journey token budget — checked on every call and never delegated to prompts. Breaching a cap degrades the journey to human review with no write performed.
_Avoid_: prompt limits (caps live in code, not instructions), rate limits (those are the Host's per-user ingress quotas)

**Approval Token**:
In the demo services, the single-use token the Approval Service issues when an approval is granted under the required role; **Provisioning** refuses to execute without a matching approved `{Access Request, approvalToken}` pair. PlatformCore's own journey approval is the equivalent shell-side binding (plan hash + target identity + required role + expiry, single-use).
_Avoid_: approval (the human decision record; the token is its bearer artifact), access token (reserved for OAuth/JWT credentials)

**Demo Service**:
One IAM bounded context (S1–S13, with Reporting & Audit + Identity Risk combined, plus PAM and Machine Identity) running as its own local ASP.NET app on a fixed port with seeded in-memory state from the **Seed Cast**; a restart resets it. Demo Services are local stand-ins exercised by PlatformCore over HTTP, not production microservices.
_Avoid_: mock/ stub service (the word for the deterministic model provider is StubChatClient; a Demo Service is a full app with real endpoints)

**Seed Cast**:
The one consistent dummy scenario (`SeedCast.Create()`) seeded identically into every **Demo Service** process — same identities, accounts, applications, entitlements, Business Roles, requests, campaigns, NHIs and drift sets — under a fixed demo clock, so cross-service flows and the dashboard show a coherent estate.
_Avoid_: fixture (a test fixture is per-test data; the Seed Cast is the shared demo estate), test data (implying it exists only for tests)
