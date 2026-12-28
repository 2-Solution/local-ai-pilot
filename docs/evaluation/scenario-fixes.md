**Rounds** (ADR 0009: fix general causes, re-run, until no outlier is left or each remaining one has a concrete reason):

| round | gross outliers | causes fixed |
|---|---|---|
| baseline | 88 | - (pre-fix code; the first draft of the outlier definition counted 105, the final definition 88) |
| 1 | 10 | the eight causes below |
| 2 | 10 | cross-source consensus check (ADR 0012): no value on the recorded data is fundamentally wrong by the rule and no capability claim is overruled - with the built-in sources no model has four sources in one dimension, so the check has nothing to judge yet; all ten remaining outliers have a concrete reason (below), the loop continues with ADR 0013 |
| 3 | 6 | architecture-aware memory and speed (ADR 0013, cause 9): the MoE active share from the config's dimensions (the recorded Hugging Face metadata now carries them), expert offload, KV reads, routing and multi-GPU costs; the speed estimates are checked against 18 recorded real measurements (none off by more than ×2, median ×1.13). cpu-64 data and programming+data keep their main model, but one of our top 5 is now in the reference's top 10; on gpu-32 the larger MoE qwen3.5-122b-a10b with experts in RAM (about 14 tok/s) replaces gpt-oss-120b as the fallback |
| 4 | 7 | the whichllm source (LiveBench copy, name table, llama.cpp speed runs; nothing derived from Artificial Analysis): no rule change. LiveBench (51) now backs qwen3-next-80b-a3b-thinking on cpu-64 programming+data, a leaderboard the reference does not use, so that scenario is again counted as "no leaderboard value" |
| 5 | 19 | the operator's memory rules (ADR 0016): the fallback may use the whole GPU + RAM, the main model may spill into RAM when fast enough, tight models load with a q8_0 KV cache or a smaller context, inherited fine-tune values are discounted, close calls offer variants. The reference's fit rule was widened at the same time (GPU + 75 % RAM, the RAM part at the GPU's 0.7 efficiency), so this column is **not** comparable with round 4. Regression: 88 of 180 main models spilled into RAM - mostly 30B-A3B MoE models whose high catalog estimate (low benchmark coverage) beat measured smaller models - and 167 scenarios were "close calls" |
| 6 | 24 | a spilling main model loses 3 points, a variant must be better on one axis. Still a regression: the penalty moved the picks to estimate-heavy GPU-only models (granite-4.2-8b:vllm, which was also sized as a Q4 file - a bug, fixed below), close calls 159. **Stopped: no improvement in round 6** (operator stop rule: stop as soon as a round brings no improvement) |
| shipped | 5 (GPU-only reference) / 36 (GPU + RAM reference) | conservative defaults by principle, not fitted to the references: a main model spills into RAM only when no model fully on the GPU is within the switch margin (10 points) of it; a close call needs a score gap below 3 points and a material gain (1.5x faster while the recommendation is below 20 tok/s, or 10 quality points); vLLM/transformers entries without a quantization label are sized as BF16 and never spill. Judged like-for-like with round 4 (GPU-only reference): 5 outliers (≤ 7), top 3 / top 5 123 / 133 (≥ 117 / 129), overlap@5 2.36; close calls 16 of 180, RAM spill 37. Against the widened reference 36 outliers: it admits dense 26-32B models split over an 8-16 GB GPU and RAM at 70 % RAM efficiency, which LocalAI-Wizard's measured speed rule (ADR 0013: dense layers read RAM at 0.30) puts below 5 tok/s - whichllm does not propose them there either; the widened rule is reported, not used to accept outliers |
| + speed floor | 5 (GPU-only reference) | the effective RAM bandwidth (measured / computed / assumed; the profiles carry measured values, so unchanged) and the relative speed floor `MinSpeedVsLessRamPercent` 50 (ADR 0016). Same numbers as the shipped defaults: 5 outliers, top 3 / top 5 123 / 133. **Stopped: no improvement** (operator stop rule); the shipped defaults stay, with the 50 % floor on, since it removes nothing the reference wants and guards slow RAM splits on real machines |

Each fix has a unit test in `tests/TwoSolution.LocalAiWizard.UnitTests/Domain/ScenarioFixTests.cs` that fails without it.

1. **A model of unknown size is not proposed.** Four frontier MoE models (Kimi K2.6, GLM 5.2, DeepSeek V3.2/V4 Pro)
   had no size in the catalog; "unknown fits" let them win on an 8 GB GPU. The ranking now skips a not installed
   model whose size nothing tells (installed ones stay: the runtime already holds them).
2. **The card's maximum context is no load setting.** The memory need used the context the model card advertises
   (256k, 1M) when the catalog config had none; LocalAI loads 32k then. Qwen3.8-27B "needed" 80 GB on a 96 GB GPU.
3. **The fallback is never dominated by the main model.** Whenever the main model is better, faster and smaller, the
   candidate is skipped, also when one of them has no measured speed.
4. **Only attention layers hold a KV cache.** Hybrid models (Qwen3.5+, Nemotron-H, Jamba, LFM2) mix linear attention,
   Mamba or conv layers with a few attention layers; the KV estimate counted every layer (Qwen3.8-27B: 8 GB instead
   of 2 GB at 32k), so it did not fit a 24 GB GPU.
5. **An unmeasured benchmark is unknown, not bad.** The uncovered share of a use case was filled with the heuristic
   at 60 % trust, so a new model measured by two leaderboards lost to an older one measured by five (gpt-oss-120b
   beat Qwen3.8-27B). Now the model's *own* measured level carries into the gap at the same trust; values inherited
   from a base model do not (fine-tunes would beat the measured originals otherwise).
6. **A computer-use agent is no coding model.** The gallery tag "agent" means code and tools; for desktop/browser
   agents (tag computer-use, gui-agent, browser-use, gui) it now means tools only. UI-Mate-27B had been the coding pick.
7. **A vision projector says nothing about the weights.** `mmproj-F16.gguf` made a Q4 model count as BF16 (70 GB for
   Qwen3.5-35B-A3B); projector and MTP draft files are ignored for the quantization.
8. **Active parameters of a MoE come from the card, the lineage or the config.** '26B-A4B' in the card, '-A3B' in a
   base repository, or `num_experts` / `num_experts_per_tok` from config.json (the Hugging Face source now reads
   them; `experts` / `activeExperts` are new optional fields of the metadata document). A MoE without them had no
   speed estimate and slipped past the speed gate; a "moe" tag on a dense model (Qwen3-32B) is overruled by the
   config.

9. **Speed and memory follow the architecture** (round 3, ADR 0013). A MoE reads only the picked experts plus
   attention, shared experts and embeddings per token (from config.json's dimensions, not the name's rounded total:
   gpt-oss-120b had 9B active instead of 5B); experts that do not fit the GPU go to RAM first; a CPU-only MoE keeps the
   bandwidth rule of ADR 0002 (a first draft read the non-expert part at GPU speed on a CPU machine and made
   gpt-oss-20b-neo the pick in three more cpu-16 scenarios; the fix has a test in `ArchitectureAwareTests`).

**Accepted outliers** (the test allows them, see ADR 0009):

- *cpu-16 creative, office+support+creative - gpt-oss-20b-neo "too slow"*: the reference reads 20B as dense; the
  config shows a MoE with about 4B active, which runs well above 5 tok/s on that CPU.
- *gpu-8 creative - pocket-26b (shipped defaults)*: a 26B MoE with 4B active and its experts in RAM, chosen because
  no model fully on the GPU comes within 10 points of it (ADR 0016); the GPU-only reference cannot admit a RAM split.
- *cpu-32 data - nemotron-3.5-lightning instead of pocket-26b*: a close call on our scale (53 vs 50); the reference
  credits the Gemma 4 leaderboard values to the Korean fine-tune POCKET-26B.
- *cpu-64 programming+data - qwen3-next-80b-a3b-thinking (since round 4: backed by whichllm's LiveBench copy, which the reference does not read)*:
  models without a leaderboard row of their own that LocalAI's catalog and the base model's values rate high; the
  reference only knows models with exact rows.

Resolved with the shipped defaults: *gpu-8 data, programming+data* (gemma-3-4b) and *gpu-12 programming+data*.
Found in the round-6 review and checked: qwen3-14b's "no leaderboard value" is correct (its rows are ECI and BFCL only,
none of the programming or office reference leaderboards); ternary-bonsai-2.5-27b and the Qwen3-Next "thinking" entry
carry values through their lineage (a quantization of Qwen3.8-27B; a name mapping to the Qwen3-Next line) that the
reference, which matches exact names only, cannot see - tracked as an improvement (a ternary re-training and a thinking
variant should not count as the same weights).

Resolved in round 3: *gpu-32 programming, programming+data - fallback gpt-oss-120b* (a larger MoE with experts offloaded
to RAM is now estimated correctly and preferred) and *cpu-64 data*.

## Checks after the shipped defaults (25.12.2026, no tuning)

Both changes were run on the same snapshot against the committed code (59a1fd6), all 180 scenarios, GPU-only
reference.

- **Parallel requests (ADR 0017)** at concurrency 1: the output is identical in all 180 scenarios.
- **Backend host-RAM overhead (ADR 0016).** The main pick is unchanged in every scenario, and so are the totals:
  5 gross outliers, top 3 / top 5 123 / 133, 146 fallbacks with no problem. Mean overlap@5 goes from 2.36 to 2.39,
  close calls from 16 to 17. Where it shows:
  - No change on any GPU profile from 24 GB up, the dual GPU or the workstation.
  - cpu-16: the 1 GB llama.cpp overhead takes the q8_0 KV cache or a smaller context earlier, so the main model's RAM
    part shrinks (11.9 → 11.5 GB). Seven top-5 lists change; overlap@5 rises in five scenarios.
  - cpu-64: the same load-setting change in 9 placements.
  - gpu-16 general: a different fallback (mistral-5-nano → qwen3-next-80b-a3b-thinking).
  - unified-64: 4 different fallbacks.
  - The fallback changes come from the main model's backend overhead now leaving less RAM beside it.

The workstation check of ADR 0017 is in [concurrency-check.md](concurrency-check.md).
