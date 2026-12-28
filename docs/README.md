# Documentation

Everything that isn't code lives here. For the project overview, run instructions,
and the implemented endpoint/service map, start with the [root README](../README.md);
for domain vocabulary see [`GLOSSARY.md`](../GLOSSARY.md).

## Architecture

| Document | What it covers |
| :--- | :--- |
| [architecture/architecture.md](architecture/architecture.md) | Agentic platform deep dive — guardrails, intent router, context/RAG, model gateway, workflow runtime, HITL/critics, token propagation, observability, evals — plus the implemented PlatformCore map (§6). |
| [architecture/iam-services.md](architecture/iam-services.md) | The 9 IAM domains, 5 enterprise platforms, 13 bounded-context microservices, and the implemented demo services (§7). |
| [architecture/request-flow-walkthrough.md](architecture/request-flow-walkthrough.md) | End-to-end sequence walkthroughs for the 6 IAM use cases (access request, JML, certification, PAM/JIT, NHI rotation, ITDR) plus the implemented read-only query flow (§7). |

## Evaluations

| Document | What it covers |
| :--- | :--- |
| [evals/evals-video-review.md](evals/evals-video-review.md) | Evaluation of PlatformCore against the "AI Evals for Everyone" framework: chapter mapping, severity-ranked gaps, and the §7 eval suite specification (implemented in `tests/AgenticIam.PlatformCore.Tests/*EvalTests.cs`). |

## Decisions & agent conventions

| Area | Contents |
| :--- | :--- |
| [adr/](adr/) | Architecture Decision Records — e.g. [ADR-0001](adr/0001-non-human-identity-per-business-application.md): one Non-Human Identity per Business Application. |
| [agents/](agents/) | How agents work in this repo: issue tracker (`.scratch/<feature>/`), triage labels, and domain-doc conventions. See also [`AGENTS.md`](../AGENTS.md). |

## Images & prototypes

| Area | Contents |
| :--- | :--- |
| [assets/images/](assets/images/) | `agentic-iam-architecture.png` — the architecture diagram shown in the root README. |
| [prototypes/](prototypes/) | Standalone HTML prototypes: multi-agent topology (08) and human interfaces (14). |

## Code & tests (not under `docs/`)

- `src/AgenticIam.PlatformCore/` — production core library (domain, routing, RAG context, specialists, MAF workflow, deterministic `JourneyEngine` shell, model gateway, guardrails).
- `src/AgenticIam.PlatformCore.Host/` — HTTP host (:5150) exposing the journeys API.
- `src/AgenticIam.Demo.*/` — local demo services/UI launched by the Aspire AppHost (see root README "Run the local demo").
- `tests/AgenticIam.PlatformCore.Tests/` — xUnit tests + eval suites; `src/AgenticIam.EvalHarness/` — golden-scenario and real-model product eval runner.
