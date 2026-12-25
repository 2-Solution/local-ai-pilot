# 0001 Five layers, a real Startup, ArchUnitNET rules

Status: accepted 2026-12-25

## Context

LocalAiPilot started as `usecases.py` inside the 2Solution AI Platform Center (aipc ADR 0074): selection rules, HTTP
calls to LocalAI, file state and page handlers in one module. As a service of its own it must run without aipc, talk to
other inference systems later and accept new data sources without touching the rules. 2Solution's standard for new
projects (CLAUDE.md "Stack and test standards") is C# on the current .NET LTS with a real `Startup.cs`.

Existing software checked: the comparable open-source advisors (whichllm, llmfit, llmrank, localllm-advisor; all MIT)
are command-line tools or static sites with the rules and the data access in the same modules; none is a service with
ports for a runtime. The layering is therefore our own; the rules they implement are credited in ADR 0002.

## Decision

Five projects, .NET 10 (LTS):

| Layer | Holds | May use |
|---|---|---|
| `Abstractions` | contracts (API records), ports (`IInferenceSystem`, `IHostActions`, `IStateStore`, `ISourceRegistry`, `ISource`), protocol documents | nothing |
| `Domain` | the pure rules: memory, speed, evidence, scoring, selection, findings, switch state machine | nothing (no framework, no I/O) |
| `Application` | use cases over the ports | Domain, Abstractions |
| `Infrastructure` | adapters: LocalAI client, host actions client, file store, safe fetcher, source connectors, JSON Schema check | Abstractions |
| `Host` | `Program` (builds the host), `Startup` (`ConfigureServices`, `Configure`), options, endpoints, loops, OpenAPI | all |

The rules are tested with **ArchUnitNET** (`TngTech.ArchUnitNET.xUnitV3`) in `tests/TwoSolution.LocalAiPilot.ArchitectureTests`:
Domain and Abstractions depend on no other layer and on no web, configuration, DI, HTTP or file API; Application not on
Infrastructure, Host or those frameworks; Infrastructure not on Domain, Application or Host; the Host has a `Startup`
with `ConfigureServices` and `Configure`. A deliberate violation (a Domain class using `HttpClient` and `File`) was shown
to fail the rules once, and the test `AViolationIsDetected` keeps proving the checker finds violations.

## Consequences

- Another inference system is a new adapter behind `IInferenceSystem` (`Inference:Provider`), no rule changes.
- The first run of the rules found the Application using `HttpRequestException`; it now only reads exception messages.
- Configuration, HTTP and files stay in Infrastructure and Host; Domain tests need no fakes.
