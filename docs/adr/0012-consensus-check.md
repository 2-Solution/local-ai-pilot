# 0012 Cross-source consensus check

Status: accepted 2026-12-25

## Context

Sources make mistakes: a mismatched model name, a broken scraper, a stale table, a run with a wrong setting. A single
wrong value can decide a proposal. The operator asked that a value is treated as an error of its source when the
other sources clearly contradict it - but only when it is **fundamentally wrong, not merely different**: benchmarks
measure different things and moderate disagreement is normal.

Existing software checked: robust outlier rules (median and MAD, the "modified z-score" of Iglewicz and Hoaglin with
3.5 as the usual cut-off; Huber/Tukey weights) are standard in statistics; leaderboard aggregators (whichllm, llmfit,
Artificial Analysis) average or pick one source and do not cross-check them.

## Decision

- Values are compared only on the common (z-fitted) scale and only within one **capability dimension**: general (ECI,
  arena overall, AA index), code (SWE-bench, Aider, Terminal-Bench, arena coding), tools (BFCL), long context,
  creative, translate, legal, medical. A custom benchmark is its own dimension. Different skills are no contradiction.
- Per model and dimension each source contributes one value (the mean of its benchmarks there). A value is
  **excluded** only when all hold: at least `MinSources` (3) *other* sources measured the model there; at least
  `Majority` (0.67) of them lie on the same side, each at least `MinPointGap` away; robust z (median and MAD of the
  others, spread at least 2 points) >= `MinRobustZ` (3.5) and gap >= `MinPointGap` (25 points of 0-100).
- No graded downweighting by default (`Mode: "exclude"`); `Mode: "downweight"` keeps such a value at
  `DownweightFactor` (0.25) instead. A value a use case depends on alone (its benchmark is the only one of a use-case
  profile that measured the model) is never excluded, only downweighted.
- **Capability claims**: a LocalAI tag or vendor claim of an ability stops counting when at least `Majority` of the
  benchmarks that measured the ability on the model itself (at least `CapabilityMinBenchmarks`, 2) place it in the
  bottom quartile (`WeakBelow`, 40 on the common scale). The verdict is shown as independent evidence.
- Transparency: the explanation names every downweighted or excluded value ("value from X excluded: deviates from 3
  of 4 sources", with links); `GET /api/v1/sources` shows per source how many values were judged, downweighted and
  excluded; a source whose judged values are excluded at `SourceFindingRate` (0.2) or more, with at least
  `SourceFindingMin` (3) exclusions, becomes the finding `source_suspect` (likely broken or stale).
- Configuration `Weights:Consensus { Enabled, MinSources, Majority, MinRobustZ, MinPointGap, Mode, DownweightFactor,
  WeakBelow, CapabilityMinBenchmarks, SourceFindingRate, SourceFindingMin }`, validated like the other weights.

- **Mirrors are one witness.** Per model and benchmark id only one value enters the book (the best variant), whichever
  source delivered it; an aggregator that re-publishes a benchmark (whichllm's LiveBench copy) keeps that benchmark's id,
  so it can never add a second vote for or against the same measurement.

## Consequences

- With the built-in sources most models have at most three sources per dimension, so the rule rarely fires; it is a
  safety net that grows with every source the operator adds. The scenario report lists every value it excluded so
  that nobody has to trust it blindly.
- One source with a systematic error shows up as a finding instead of silently skewing proposals.

## References

- Median and MAD instead of mean and standard deviation, so one wrong source cannot shift the reference: Leys et al.,
  *Detecting outliers: Do not use standard deviation around the mean, use absolute deviation around the median* (2013),
  https://doi.org/10.1016/j.jesp.2013.03.013.
- Benchmarks disagree legitimately; only gross contradictions count: Perlitz et al., *BenchBench* (2024),
  https://arxiv.org/abs/2407.13696.
