# 0007 Test stack

Status: accepted 2026-12-25

## Context

The operator defined standard test frameworks for all new projects (25.12.2026) and asked that LocalAiPilot use them
from the start. The first version had a hand-written runner and reflection-based architecture checks.

Existing software checked: xUnit v3 runs on Microsoft.Testing.Platform (`dotnet test` in .NET 10 selects it through
`global.json`); Shouldly gives readable failure messages; NSubstitute is the lightest common mocking library;
`Microsoft.AspNetCore.Mvc.Testing` hosts the real Startup in memory; ArchUnitNET has an xUnit v3 integration.

## Decision

- Unit tests: **xUnit v3** + **Shouldly** + **NSubstitute** (`tests/TwoSolution.LocalAiPilot.UnitTests`).
- API tests: **WebApplicationFactory** over the real Startup; every outbound call goes to an in-memory handler
  (`OutboundHttp`), no network.
- Architecture tests: **ArchUnitNET** (ADR 0001).
- Scenario tests: recorded real data (ADR 0009) in the same test run.
- For projects with a UI or a database: bUnit, Testcontainers, Playwright.
- `dotnet test --solution LocalAiPilot.slnx` runs everything; CI runs the same.

## Consequences

- Fixtures with excerpts of real source data live in the test project (licenses in NOTICE).
