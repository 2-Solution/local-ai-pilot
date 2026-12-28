# Architecture decision records

Every decision that shapes LocalAI-Wizard gets an ADR in the same change that makes it (CLAUDE.md). Records up to 0019 were
written under the first name, LocalAiPilot, and keep it ([0020](0020-the-name-localai-wizard.md)). Format: Status ·
Context (including the existing software that was checked) · Decision · Consequences.

| ADR | Title | Status |
|---|---|---|
| [0001](0001-architecture.md) | Five layers, a real Startup, ArchUnitNET rules | accepted 2026-12-25 |
| [0002](0002-selection-and-scoring.md) | Selection and scoring pipeline | accepted 2026-12-25 |
| [0003](0003-sources-and-protocol.md) | Source Protocol v1, kinds, Every Eval Ever, configurable built-ins | accepted 2026-12-25 |
| [0004](0004-localai-knowledge.md) | LocalAI knowledge: the capability layer | accepted 2026-12-25 |
| [0005](0005-configurable-weights.md) | Configurable weights | accepted 2026-12-25 |
| [0006](0006-findings-and-daily-check.md) | Findings API and the caller's daily check | accepted 2026-12-25 |
| [0007](0007-test-stack.md) | Test stack | accepted 2026-12-25 |
| [0008](0008-license-and-name.md) | Apache-2.0, NOTICE, the name LocalAiPilot | accepted 2026-12-25; name replaced by 0020 |
| [0009](0009-scenario-comparison.md) | Scenario comparison against real sources | accepted 2026-12-25 |
| [0010](0010-logging.md) | Structured logging (Serilog, correlation ids, no secrets) | accepted 2026-12-25 |
| [0011](0011-persistence-ef-core.md) | Persistence on EF Core (SQLite or PostgreSQL) | accepted 2026-12-25 |
| [0012](0012-consensus-check.md) | Cross-source consensus check | accepted 2026-12-25 |
| [0013](0013-architecture-aware-fit-and-speed.md) | Architecture-aware fit and speed | accepted 2026-12-25 |
| [0014](0014-health-resilience-problem-details.md) | Health checks, resilience, Problem Details | accepted 2026-12-25 |
| [0016](0016-memory-rules-and-variants.md) | Memory rules: fallback budget, RAM spill, tight memory, derivatives, close calls | accepted 2026-12-25 |
| [0017](0017-throughput-under-parallel-requests.md) | Throughput under parallel requests (concurrency) | accepted 2026-12-25 |
| [0018](0018-ranked-proposals.md) | Ranked proposals: count parameter, always-on speed/quality options, fallback quality rule | accepted 2026-12-26 |
| [0019](0019-core-library-and-client-packages.md) | Core library and typed client as NuGet packages | accepted 2026-12-26 |
| [0020](0020-the-name-localai-wizard.md) | The name LocalAI-Wizard | accepted 2026-12-28 |
