# 0013 Architecture-aware fit and speed

Status: accepted 2026-12-25

## Context

Memory and speed were estimated as if every model were a dense transformer: all weights read per token, the KV cache
from the layer count. That is wrong for most current models. A mixture of experts (MoE) keeps every expert resident but
reads only the routed ones per token; Multi-head Latent Attention (MLA) compresses the KV cache; sliding-window layers
cap it; hybrid models (linear attention, Mamba) hold a KV cache only in their few attention layers; vision projectors
and MTP/draft heads add memory. The scenario comparison (ADR 0009) showed the consequences: gpt-oss-120b counted 9B
active parameters instead of about 5B (the name's rounded "120b" landed in the active share), and a MoE whose active
share nothing told got a made-up speed.

Existing software checked: whichllm and llmfit read MoE active parameters from names and tables and estimate speed
from bandwidth; llama.cpp's `--n-cpu-moe` / `--override-tensor` keep experts in RAM and attention on the GPU;
LM Studio and Ollama estimate memory from file sizes only. None of them validates its speed estimate against recorded
measurements.

Research the rules rest on (see the README, "Research behind the design"):

- decoding is bound by memory bandwidth (roofline): Yuan et al. 2024, https://arxiv.org/abs/2402.16363;
- the KV cache scales with the KV heads (MQA https://arxiv.org/abs/1911.02150, GQA https://arxiv.org/abs/2305.13245),
  MLA compresses it (DeepSeek-V2, https://arxiv.org/abs/2405.04434), windowed layers cap it (Mistral 7B,
  https://arxiv.org/abs/2310.06825; Gemma 2, https://arxiv.org/abs/2408.00118), SSM layers hold none (Mamba,
  https://arxiv.org/abs/2312.00752; Jamba, https://arxiv.org/abs/2403.19887);
- MoE: memory follows the total, speed the active parameters (Switch Transformers, https://arxiv.org/abs/2101.03961;
  Mixtral, https://arxiv.org/abs/2401.04088); experts can be offloaded to RAM (Eliseev & Mazur 2023,
  https://arxiv.org/abs/2312.17238);
- draft/MTP heads speed up decoding only if the backend uses them (Leviathan et al. 2022,
  https://arxiv.org/abs/2211.17192).

## Decision

- **Classification** (`Shapes.Of`, Domain): kind `dense`, `moe` or `unknown`, plus traits `moe`, `shared_experts`,
  `mla`, `gqa`, `mqa`, `sliding_window`, `hybrid`, `mtp`, `projector`, `low_bit`. Sources: config.json through the
  metadata source (new optional `dims` of the architecture: hidden and FFN sizes, per-expert and shared-expert sizes,
  vocabulary, `kv_lora_rank`, `qk_rope_head_dim`, MTP layers, leading dense layers, model type, all layers), the
  catalog's name, card and files.
- **Active parameters of a MoE**, most specific first: the name or card ('-A3B', '3B active'); the config's dimensions
  (non-routed parameters - attention, dense layers, shared experts, embeddings - plus the routed share
  `moe_layers × experts × 3 × hidden × moe_ffn × k/E`); the config's expert ratio; a lineage repository's name. A MoE
  with none of these has an **unknown speed**: no number, confidence `unknown`, it can never win on speed (no
  Pareto dominance, no speed bonus).
- **Speed** per token: `GPU bytes / (0.96 × GPU bandwidth) + RAM bytes / (RAM bandwidth × share) + 2.4 ms` plus
  3 ms for a GPU/CPU split, 0.5 ms per further GPU of a layer split, 0.05 ms routing work per MoE layer. Bytes read:
  the active weights and the KV cache of a 4k working context. A MoE whose experts do not fit the GPU keeps routed
  experts in RAM first (like `--n-cpu-moe`): per token only the picked experts' RAM share is read at 0.43 of the RAM
  bandwidth, dense layers in RAM at 0.30. A CPU-only MoE keeps the ADR 0002 rule. Backend factor: 1.0 for llama.cpp
  and unknown backends, 0.5 for plain transformers.
- **Memory**: all experts resident (the total parameters or the file size); KV from the attention layers only, MLA as
  one latent of `kv_lora_rank + qk_rope_head_dim` per layer, sliding-window layers capped at the window; a vision
  projector (0.9 GB) and an MTP/draft file (3 % of the weights) when the size is computed from the parameters; the
  0.5 GB overhead stays. BitNet b1.58 (`i2_s`, `tq1_0`, `tq2_0`) is its own quantization entry: 0.26 bytes per
  weight, no penalty (trained ternary, not quantized afterwards).
- **Validation against real measurements**: `tests/Scenarios/recorded/measurements-llamacpp.json`, a document of kind
  `measurement` with 18 llama-bench decode speeds from the llama.cpp performance discussions (one link and date per
  row) and each model's config.json. One unit test per architecture type (dense MHA, dense GQA, sliding window, MoE,
  hybrid dense, hybrid MoE, multi-GPU split) requires `0.6 ≤ estimate / measured ≤ 1.6`; the speed order on the same
  hardware must match. In the scenario harness an estimate off by more than ×2 is a gross outlier.
  Result: median ×1.13, worst ×1.44, none outside the band. Not covered by a measurement: MLA and BitNet speed
  (memory rules tested instead).
- **Own measurements recalibrate per kind**: the calibration ratio (measured / estimated, median, clamped 0.3-3) is
  computed per architecture kind; a kind without own measurements uses the overall ratio.
- The bandwidth table gained the cards of the measurement set and common consumer cards (data sheet values).

## Consequences

- Speeds of MoE models are no longer guesses from the name; the harness checks every estimate against a real
  measurement, so a rule change that breaks one architecture fails a test.
- The protocol's metadata document has an optional `dims` object and the measurement document's hardware an optional
  `count` (GPUs of a layer split); existing sources stay valid.
- Scenario comparison round 3: 6 gross outliers (was 10), see docs/evaluation/scenario-fixes.md.
- Still estimates: tensor-parallel splits, speculative decoding gains and backend-specific kernels are not modelled;
  own measurements correct them per kind.
