# 0002 Selection and scoring pipeline

Status: accepted 2026-12-25

## Context

The first version (aipc ADR 0074) ranked models by a heuristic from catalog tags and size. It could not tell a strong
model from a weak one of the same size, ignored benchmarks and guessed memory with a flat KV estimate. The operator asked
for a choice that uses real benchmark data, shows its sources and stays stable (no switching back and forth).

Existing software checked (read-only, 25.12.2026):

- **whichllm** (MIT): evidence tiers for benchmark lookups (direct, base model, variant, same line), lineage through
  Hugging Face `base_model`, a name table (`aa_names.json`) and a quantization quality table. Adopted: the tiers and
  lineage idea; bundled: the name table. Not used: its scraped Artificial Analysis values, its quant table (we use a
  graded table of our own with the same order of magnitude).
- **llmfit** (MIT): memory fit bands, KV cache from the architecture, a tool-call probe through the real runtime.
  Adopted as ideas (bands ≤60/85/98 %, KV formula, probe ok/flaky/broken).
- **llmrank** (MIT): a source URL and an update date on every score. Adopted as the rule that every external value
  carries link, date and scale version.
- **localllm-advisor** (MIT): the √coverage damping for partly missing benchmarks. **fm-leaderboarder** (archived,
  Apache-2.0): an own per-use-case evaluation; considered, not built.

None of them has a catalog of the runtime that installs the models, a switch with fallback, keep-or-switch
hysteresis, ratings or domain use cases; those stay ours.

## Decision

The ten steps in the README ("How it works") with these numbers:

1. Lineage: catalog entry → Hugging Face repository → `base_model` (string or list, at most 5 hops) plus the override
   table; merges are excluded.
2. Hard filters: speech/embedding, base models, merges, context below 8k (main) or 64k (fallback), "not good" ratings.
3. Memory: weights + KV (`2 × layers × kv_heads × head_dim × ctx × bytes`, sliding windows capped; else 3.5 MB per B
   active parameters per 1k tokens; else 0.1 GB per 1k) + 0.5 GB; a model may use 85 % of the GPU memory and fits up
   to the 98 % band. The fallback budget is the GPU left by the main model plus 80 % of the RAM.
4. Speed: `bytes / (0.96 × bandwidth) + 2.4 ms` per token; from RAM a MoE expert reads 0.43 of the bandwidth, dense
   layers 0.30; a split adds 3 ms; calibrated by measured speeds; gate 5 tok/s, soft factor √(tok/s / 8) below 8.
5. Evidence tiers: direct 1.0, base model 0.60, variant 0.55, same line 0.22-0.40 (size ratio 0.5-2.0), vendor 0.40;
   a source's weight caps the tier weight; frozen sources (older than 180 days, or marked) are capped (LMArena 82,
   BFCL 78) and lose 12 % per newer generation (floor 0.55).
6. Common scale: each benchmark is fitted to the anchor (Epoch Capabilities Index, else LMArena overall) by mean and SD
   over at least 8 shared models, anchor mapped to mean 50, SD 15; the scale version (`s1:<date>:<anchor>`) is stored.
   A use case is the renormalised weighted mean of its benchmarks; with fewer than two found it is averaged with the
   general profile.
7. Final score: `(bench × √coverage × tier + 0.5 × log2(params)) × (1 − quant penalty)` + the estimate for the
   uncovered part (`estimate × 0.6 × (1 − √coverage × tier)` while a snapshot exists) + own runs (from 20 runs: up to
   −30, or +2) + recency (only without a benchmark) + the LocalAI-only bonus (ADR 0004) − penalties, times the speed factor.
8. Tool probe: 5 tool calls; ≥ 90 % ok, ≥ 50 % flaky (−5 as fallback for tool use cases), else broken (never the fallback).
9. Pareto filter on quality, speed, memory; the fallback must beat the main model when both are measured.
10. Keep or switch: margin 10 points (+10 over a model rated "good"); a gain resting only on estimates never switches
    away from what runs. Ties: newer generation, then installed.

Unknown is not unfit: a running model whose abilities are unknown is kept; an unknown ability is a small penalty
(ADR 0004). Every external signal carries source, link, date, scale version, tier, origin and the weights that applied.

## Consequences

- Proposals are explainable value by value and stable; small gains do not cause downloads.
- The port of aipc's tests showed two regressions of the first C# version, both fixed: an unknown ability counted half
  of a shown one (a general model then tied a dedicated coder), and a model that shows none of the use case's
  abilities no longer ranked below the others.
- Measurements (kind `measurement`) are read and listed but not yet part of the speed calibration.

## References

The research behind these rules (README, "Research behind the design"; links checked 25.12.2026):

- Use-case-specific scores instead of one number: Liang et al., *HELM* (2022), https://arxiv.org/abs/2211.09110.
- Benchmarks disagree and are aligned on a common scale before they are combined: Perlitz et al., *BenchBench* (2024),
  https://arxiv.org/abs/2407.13696.
- Missing values are unknown, not bad (√coverage, estimate for the gap): Polo et al., *tinyBenchmarks* (2024),
  https://arxiv.org/abs/2402.14992.
- Vendor-reported and static scores weigh less (contamination): Xu et al. (2024), https://arxiv.org/abs/2406.04244;
  White et al., *LiveBench* (2024), https://arxiv.org/abs/2406.19314.
- Arena rankings are community evidence, capped when frozen: Chiang et al. (2024), https://arxiv.org/abs/2403.04132;
  Singh et al., *The Leaderboard Illusion* (2025), https://arxiv.org/abs/2504.20879.
- The graded quantization penalty: Dettmers & Zettlemoyer (2022), https://arxiv.org/abs/2212.09720; Huang et al.
  (2024), https://arxiv.org/abs/2404.14047; llama.cpp k-quants, https://github.com/ggml-org/llama.cpp/pull/1684.
- Speed from the memory bandwidth (roofline): Yuan et al. (2024), https://arxiv.org/abs/2402.16363; the architecture
  rules are in ADR 0013.
