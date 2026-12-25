# 0005 Configurable weights

Status: accepted 2026-12-25

## Context

Every number of ADR 0002 and 0004 is a judgement: how much a community leaderboard is trusted, which benchmarks make
up "programming", how much margin a switch needs. Operators with other priorities (or their own legal benchmark)
must be able to change them without a release.

Existing software checked: whichllm and llmrank hard-code their weights; llmfit reads a rubric file per test set but
no scoring weights.

## Decision

A `Weights` section with defaults in code: `Origins`, `UseCases.<id>.Benchmarks` and `.Abilities`, `Signals`,
`Quantization`, `Ranking`, `Anchors`, `FrozenCaps`, plus `Capabilities:Tags`. Overrides merge over the defaults (single
values replace, new use cases and benchmark ids are added, 0 removes). Values are validated with their path; an invalid
reload keeps the last valid set. `GET /api/v1/settings/weights` shows the effective values;
`appsettings.Weights.example.json` lists every default. Each signal of a proposal names the weights that applied
(`use_case_weight`, `source_weight`, tier `weight`).

## Consequences

- The defaults are the tested baseline; tests prove that a changed weight changes the ranking and that invalid values
  are refused.
- Curated sources have weight 0 by rule (they name and classify, they do not measure).
