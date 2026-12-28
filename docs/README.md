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

## Images

| Area | Contents |
| :--- | :--- |
| [assets/images/](assets/images/) | `agentic-iam-implementation.png` — the implemented PlatformCore architecture diagram shown in the root README (`agentic-iam-architecture.png` is an alternate version). [screenshots/](assets/images/screenshots/) holds live-run captures (Aspire dashboard, chat approval/completion, state dashboards) plus `console-excerpt.txt`, shown in the root README visual tour. |

## Code & tests (not under `docs/`)

- `src/AgenticIam.PlatformCore/` — production core library (domain, routing, RAG context, specialists, MAF workflow, deterministic `JourneyEngine` shell, model gateway, guardrails).
- `src/AgenticIam.PlatformCore.Host/` — HTTP host (:5150) exposing the journeys API.
- `src/AgenticIam.Demo.*/` — local demo services/UI launched by the Aspire AppHost (see root README "Run the local demo").
- `tests/AgenticIam.PlatformCore.Tests/` — xUnit tests + eval suites; `src/AgenticIam.EvalHarness/` — golden-scenario and real-model product eval runner.
