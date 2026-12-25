# 0009 Scenario comparison against real sources

Status: accepted 2026-12-25

## Context

Unit tests show that each rule does what it says; they do not show that the proposals make sense. The operator asked
for a test over all plausible machines and use cases that compares LocalAiPilot's picks with what real sources
recommend, to find gross misjudgements ("totale Fehlausschläge") and fix their causes.

Existing software checked: whichllm (Python) and llmfit (Rust) rank models "by fit" from leaderboards and a simple
memory rule; localmodel.run and canirun-style sites publish no downloadable data. Running the tools would mean
installing other runtimes outside the pipeline, so the harness applies their approach (leaderboard by fit) itself.

## Decision

- `tests/Scenarios/scenarios.json`: 15 machine profiles (CPU 16-64 GB, GPU 8-96 GB, 2x24 GB, the workstation, unified
  64/128 GB) x 12 use-case sets = 180 scenarios, and per use case the leaderboards that measure it.
- `tests/Scenarios/recorded/`: real data recorded on 2026-12-25 (LocalAI gallery, Epoch AI, LMArena, BFCL, Hugging
  Face metadata including config.json); the harness runs the real connectors, refresh and loader offline over it.
- The **reference** per scenario: the exact model's raw leaderboard values as percentiles, averaged; only catalog
  models that fit by the tools' simple rule (weights x 1.15 within 90 % VRAM / 75 % RAM, >= 5 tok/s).
- A **gross outlier** is defined once and never loosened to make a number look better: no main model although the
  reference has fitting models; a main model not known to fit (size unknown or > 25 % over the reference's rule);
  main beyond #10 of the reference and > 30 points below its best; main without leaderboard value while none of our
  top 5 is in the reference top 10; a fallback that is slow, not larger, dominated or rated > 30 points below the main.
- Fixes are **general rules** with a regression test in `ScenarioFixTests` and an explanation in
  `docs/evaluation/scenario-fixes.md`: no per-scenario special case, no model name in code (only documented mapping
  overrides). The loop runs until no outlier is left or each remaining one has a concrete reason (reference data gap,
  the reference's own simplification, a model only LocalAI knows). **Stop rule** (operator, 25.12.2026, replaces
  "after five rounds"): the loop stops as soon as one round brings no improvement - gross outliers not lower and no
  quality metric (top-3/top-5 hits, overlap@5, speed checks) better. Applied after round 6 ("stopped: no improvement
  in round 6"); the shipped defaults were then set once by principle and judged like-for-like against round 4.
- A change of the **reference itself** (round 5 widened its fit rule to GPU + RAM) makes a column incomparable; the
  final report shows the shipped defaults against both the old and the new reference and judges against the old one.
- `ScenarioTests` fails when the outlier count rises above the accepted number; `LAP_SCENARIO_REPORT` writes
  `docs/evaluation/scenario-report.md` with one column per stored stage (`scenario-stages.txt`).

## Consequences

- Round 1 found eight general causes (unknown size, card context, fallback dominance, hybrid KV cache, unmeasured
  benchmarks, computer-use agents, projector files, MoE active parameters): 88 -> 10 gross outliers, each remaining
  one explained. The consensus check (ADR 0012) is reported as its own stage.
- The recorded data ages; re-recording it is a deliberate change with a new report.
- The reference is itself simplified (no KV cache, names only); an outlier can be the reference's error, which the
  report then says.

## Comparison with other tools (25.12.2026)

`tests/Comparison` records whichllm 0.6.11 and llmfit 1.1.27 on the scenario profiles (general and coding); the
`ComparisonTests` (only with `LAP_COMPETITORS` set) judge LocalAiPilot, both tools and two baselines ("largest that
fits", "leaderboard top that fits") by one reference over a shared pool: top-3 hit rate, rank percentile, fit
correctness, speed claim against the reference's bandwidth rule, gross outliers, explainability, and
leave-one-source-out. The public repository carries only the subset where LocalAiPilot is best or tied
(`docs/evaluation/comparison-report.md`); the full report and the recordings stay private with the 2Solution AI
Platform Center (they name other tools' weak spots and serve LocalAiPilot's own improvement).
