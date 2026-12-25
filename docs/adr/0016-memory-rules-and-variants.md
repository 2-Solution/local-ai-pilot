# 0016 Memory rules: fallback budget, RAM spill, tight memory, derivatives, close calls

Status: accepted 2026-12-25 (operator decisions of 25.12.2026)

## Context

The first selection rules were conservative: the main model had to fit the GPU alone, the fallback had to fit next
to it, a model that was a little too large was dropped for a weaker one, and a fine-tune without its own benchmark
rows ranked with its base model's values. The scenario comparison (ADR 0009) and the operator's review showed where
that costs quality: small GPUs got small models although a MoE with experts in RAM runs fast enough, the strongest
fallback was dropped although switching may pause the main model, and tight models lost to weaker ones that a smaller
context or a q8_0 KV cache would have avoided.

Existing software checked: llama.cpp (`--n-cpu-moe` / `-ot` expert offload, `--cache-type-k/v q8_0`, `-c`), LocalAI
model configs (`context_size`, `cache_type_k`, `cache_type_v`), whichllm (fit types gpu / partial / cpu with expert
offload, context-length option) and llmfit (run modes GPU / CPU+GPU / CPU, `--max-context`). Both tools already rank
models that spill into RAM; neither proposes a fallback.

## Decision

1. **Fallback budget.** The fallback may use the whole free GPU memory plus the usable RAM. A fallback that fits next
   to the main model is preferred: one that fits only with the main model unloaded loses
   `Weights:Ranking:FallbackUnloadPenalty` points (default 5), is marked (`unloads_main`, filter
   `fallback_unloads_main` with its GPU and RAM part, plan note `fallback_unloads_main`) so the caller knows that
   switching to it pauses the main model, and its speed is estimated from its own placement (the whole GPU first,
   the rest in RAM, a MoE's routed experts first). `FallbackMayUnloadMain=false` restores the old rule.
2. **Main model in GPU + RAM.** On a GPU machine a main model that does not fit the GPU may put the rest into RAM
   (`Weights:Ranking:MainMayUseRam`, default true) when its speed estimate from the real placement (ADR 0013: dense
   layers or a MoE's routed experts in RAM) reaches `MinTokPerSec`; below `SoftSpeedTokPerSec` the existing soft speed
   factor lowers its score. A model whose speed is unknown is never placed in RAM. At equal score the model fully on
   the GPU ranks first. The filter `memory_split` states the split: GPU GB, RAM GB, whether experts sit in RAM, tok/s.
3. **Tight memory.** Before a model is dropped for not fitting the GPU (CPU machine: the RAM), it is tried with a q8_0
   KV cache (`KvCacheQ8`, default true), then with half the context, and so on down to `MinContextTokens` (default
   8192); only then is the RAM spill of rule 2 tried. The chosen setting is part of the result (`load`: context, KV
   cache, reduced; filter `load_settings`) so the caller can write it into the runtime's model config (LocalAI
   `context_size`, `cache_type_k`/`cache_type_v`). vLLM models are sized by `gpu_memory_utilization` and never reduced.
4. **Derivatives.** A fine-tune or adapter that has no benchmark row of its own and inherits its base model's values
   (evidence tier `base_model`) loses `Weights:Signals:DerivativeDiscount` (default 0.15) of the inherited benchmark
   level, in proportion to the inherited share of the used benchmark weight. Fine-tunes no longer rank like their
   measured base model; a fine-tune with its own rows is not affected.
5. **Close calls.** After ranking, when other main candidates score within `CloseCallMargin` (default 5 points) of the
   recommendation and differ from it clearly on a trade-off axis - speed (1.5x, `CloseCallSpeedRatio`), quality
   without the speed factor (3 points, `CloseCallQualityGap`), fully on the GPU against a RAM spill, full context
   against a reduced context or KV cache, footprint (1.5x, `CloseCallSizeRatio`) - the plan carries up to
   `MaxVariants` (default 3) labelled choices from the Pareto front: `fastest`, `most_accurate`, `smallest`,
   `balanced` - a variant must be better than the recommendation on at least one axis (round 6: a choice that is only
   slower, weaker or larger is none) - each with score, quality, tok/s, size, placement, load settings and coded trade-offs against the
   recommendation, which stays marked; the plan note `close_call` says the decision was close. A clear decision (no
   candidate within the margin, or none that differs clearly) returns no variants. Choosing a variant is an ordinary
   apply with its name as the main model. The scenario report counts the close calls.

## Consequences

- Small GPUs and unified-memory machines get the strong MoE models the other tools already propose there, at a speed
  the estimate can stand behind; the fallback can be the strongest model the machine holds.
- Callers must apply the load settings (context, KV cache) to keep the memory promise, and show `unloads_main` and
  `close_call` to the operator (aipc: the use-cases page and the Autopilot suggestion offer the variants).
- Every threshold is a Weights setting; the scenario harness reruns after the change (new round in
  docs/evaluation/scenario-report.md).

## Shipped defaults (after the scenario rounds 5 and 6)

Rounds 5 and 6 of the scenario comparison regressed (19 and 24 gross outliers, 167 and 159 close calls; details in
docs/evaluation/scenario-fixes.md) and the loop stopped by the operator's rule. The defaults were then set once by
principle: a main model spills into RAM only when no model fully on the GPU is within `SwitchMargin` of it (the spill
must buy a clear quality gain; `RamSpillPenalty` 0); a close call needs a score gap below `CloseCallMargin` 3 and a
material gain - `CloseCallSpeedRatio` 1.5x faster while the recommendation is below `CloseCallComfortTokPerSec` 20, or
`CloseCallQualityGap` 10 quality points; GPU vs RAM, context and size are described but do not make a close call
alone. vLLM, transformers and SGLang entries without a quantization label are sized as BF16 and never spill (bug found
in the review). Result like-for-like with round 4: 5 gross outliers (round 4: 7), top-3/top-5 123/133 (117/129), 16
close calls of 180, 37 main models with a RAM part.

## Placement filter and resource limits (operator, 25.12.2026)

- **`Selection:Placement`** `auto` (default) | `gpu` | `ram`, overridable per request (`placement=`). It applies to
  the main model: `auto` follows the rules above, `gpu` keeps it fully on the GPU (no RAM spill; a machine without GPU
  has no candidate), `ram` treats the machine as one without GPU (the RAM's bandwidth), so the GPU stays free. The
  fallback keeps the whole-GPU-plus-RAM rule, except with `ram`, where it is RAM-only too.
- **`Resources: { GpuGb, RamGb, Gpus }`** (null = all), overridable per request (`gpu_gb=`, `ram_gb=`, `gpus=0,1`) on
  the proposal, the findings/check and apply. A limit caps the machine (`MachineTier.Within`) before anything is
  chosen, so every budget sees it - main, fallback (the whole *allowed* GPU and RAM), placement, speed, tight memory,
  variants, placement filter. A limit above the machine is clamped to it; `Gpus` drops the GPUs not listed by index.
- **Never relaxed silently:** when nothing fits the plan carries `no_candidate` plus `no_candidate_for_placement` (a
  placement other than `auto`) or `no_candidate_within_limits`. The response echoes the effective limits
  (`limits`: placement, the values asked for, the GPU memory and RAM the models may take, clamped flags).
- A null request field takes the configured default; "all" with a configured default limit means leaving the default
  empty. The scenario harness runs with `auto` and without limits.

## Effective RAM bandwidth (operator, 25.12.2026)

Every RAM/CPU speed estimate (`Memory.TokensPerSecond`, with `RamExpertShare` 0.43 and `RamLayerShare` 0.30 unchanged)
uses the bandwidth actually achievable: a measured `RamBwGbs` wins over everything; else
`min(RamMts × 8 bytes × RamChannels, CpuMaxRamBwGbs) × RamReadEfficiency` (0.7 by default - a decode's streaming read
reaches about 70 % of the DIMMs' peak; the CPU's limit covers memory controllers and fabric links such as the CCDs of
Ryzen/EPYC); without DIMM data the default 180 GB/s, reported as assumed. Inputs: section `Hardware`, the host's
detection (aipc reads `dmidecode -t memory` when allowed, else /sys or lscpu) and per request (`ram_bw_gbs`,
`ram_mts`, `ram_channels`, `cpu_max_ram_bw_gbs`); the response carries `ram_bandwidth: { value, source }` with
source `measured | computed | assumed`. The 18 recorded llama.cpp measurements and the whichllm GPU breadth check run
with unknown RAM data and are therefore unchanged (median ×1.13, worst ×1.44; 241 GPUs, median ×1.17).

## Relative speed floor (operator, 25.12.2026)

`Weights:Ranking:MinSpeedVsLessRamPercent` (default 50, 0 = off; per request `min_speed_vs_less_ram_percent`): on a
machine with a GPU, a candidate that puts part of itself in RAM must reach this percentage of the decode speed of the
best candidate (by strength) that needs less or no RAM - within the allowed resources and the placement filter, since
both shape the candidate list first. It applies to the main candidates (and so to the variants) and to the fallback;
the running model stays judged. A dropped candidate is listed in `plan.filtered` as
`slower_than_less_ram_alternative` with its tok/s, the alternative and its tok/s, and the percentage. A machine
without GPU (or placement `ram`) has nothing "with less RAM" to compare against: the floor does not apply there.

## Backend host-RAM overhead (operator, 25.12.2026)

A measurement on the platform showed that a model's host RAM is more than its spilled weights. vLLM served
qwen4-35b-a3b-fp8 on an RTX PRO 6000 with `gpu_memory_utilization` 0.55, `max_num_seqs` 256, a 262k context, prefix
caching and MTP. The model sat fully on the GPU, yet the EngineCore process held 25.2 GB of anonymous memory and 5.4 GB
of shared memory (cgroup `memory.stat`). The 80 GB of file cache next to it is reclaimable page cache and does not
count. LocalAiPilot reported "0 GB in RAM" for that model.

- **Per backend kind, a host-RAM overhead** comes on top of the model's part in RAM:
  - llama.cpp 1 GB, assumed: the server process, tokenizer and host-side buffers. A projector counts with the weights.
  - vLLM 30 GB, the measured reference above (`measured_reference`). It is flat: one measurement cannot justify a
    split into a base part and a part that grows with `max_num_seqs` and the context. Configure a smaller figure for
    small-context vLLM setups.
  - transformers 4 GB, assumed: PyTorch, the CUDA context and the loader's host copies.

  The kind comes from the model config's backend, else from the catalog entry's name (`:vllm`, `transformers`).
- **Overrides.** `Hardware:BackendRamOverheadGb` (`{"vllm": 24}`, request field `backend_ram_overhead_gb`) replaces a
  default (`configured`). A value the host measured replaces both (`measured`; `MachineData.ram_overhead_gb` from the
  host actions). The host measures anonymous plus shared memory of the backend's container or process, never the
  page cache.
- **What it counts against.** The overhead counts against the RAM budget and the RAM resource limit, never against
  the GPU:
  - The main model's fit first takes the overhead out of the usable RAM. A model whose overhead exceeds the usable RAM
    does not fit, even fully on the GPU.
  - The fallback needs room for its own overhead, beside the main model (the main model's RAM part plus its overhead
    taken out) or with the main model unloaded.
  - The memory graphic's RAM row shows the model's RAM part plus its overhead.
- **Response.** `placement.ram_overhead_gb` and `placement.ram_overhead_source` sit next to `placement.ram_gb` (the
  spilled weights). The speed rules are unchanged: the overhead is no weight read per token, so the relative speed
  floor and the spill rules still look at `ram_gb` only.
- **Effect on the harness.** Checked against the committed code on the same snapshot: every main pick and every total
  is unchanged (5 gross outliers, top 3 / top 5 123 / 133). Nothing moves on the GPU profiles from 24 GB up. The 1 GB
  llama.cpp overhead takes smaller load settings earlier on cpu-16 and cpu-64, and 5 fallbacks on gpu-16 and
  unified-64 change. Details in `docs/evaluation/scenario-fixes.md`.
