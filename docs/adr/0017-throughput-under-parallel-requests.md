# 0017 Throughput under parallel requests

Status: accepted 2026-12-25 (operator decision of 25.12.2026)

## Context

Every speed rule so far (ADR 0002, 0013, 0016) judged a model by its single-stream decode speed: one request at a
time. A platform with several users or several coding agents sends requests in parallel. Then the aggregate
throughput counts, and the speed each user sees is that throughput shared by all requests. A dense model reads its
weights once per decode step for the whole batch, so batching raises the throughput almost for free until compute or
the KV cache limits it. A MoE gains less, because a batch touches more distinct experts than a single token.

Existing software checked: vLLM (continuous batching, `max_num_seqs`, the KV cache in PagedAttention blocks),
llama.cpp server (`--parallel` / `-np` slots that share `-c`, continuous batching), LocalAI (passes these through
per model config), whichllm and llmfit (both rank by single-stream speed estimates). None of them proposes a model
for an expected number of parallel requests.

## Decision

1. **Setting.** `Selection:Concurrency` (default 1) is the number of parallel requests to expect.
   `Selection:ConcurrencyByUseCase` (use case id → count) overrides it: the highest value among the selected use cases
   applies. A request may override both (`concurrency=` on proposal, findings and check; `constraints.concurrency` on
   apply). Allowed range 1-1024; other values give 400 `concurrency_invalid`. The response echoes the value in
   `limits.concurrency`.
2. **Concurrency 1 changes nothing.** The single-stream rules stay as they are. The scenario harness runs with 1 and
   gives identical numbers (verified 25.12.2026).
3. **Batched decode step (main model).** A step of n sequences reads:
   - the active weights once: a dense model all of them;
   - for a MoE, the non-routed weights plus the routed experts the batch touches. Per MoE layer with E experts and k
     picks per token, n tokens touch E × (1 − (1 − k/E)^n) distinct experts (uniform routing). E and k come from
     config.json, the routed size from the shape (ADR 0013);
   - the KV cache of every sequence.
   The step time follows the single-stream rule of ADR 0013 with these bytes. The throughput is n / step time,
   calibrated like the single stream (judged single speed / estimate).
4. **Compute bound.** A token costs 2 × active parameters in FLOPs. The GPU's dense FP16 tensor throughput comes from
   a data-sheet table (`GpuCompute`; the host may send `tflops` per GPU). It is multiplied by `ComputeEfficiency` 0.4,
   and the slowest card of a split counts. The throughput is the lower of the memory and the compute figures
   (`basis` `batched` or `compute_bound`).
5. **KV cache limit.** Each sequence holds the KV cache of the loaded context. `max_concurrency` is 1 plus the number
   of further caches that fit next to the model's footprint, within the tight band of the budget. Requests beyond it
   wait: the throughput is that of max_concurrency sequences, shared by all n.
6. **No made-up numbers.** No batching gain is counted (`basis` `sequential`, per user = single / n) when:
   - the shape does not tell it (a MoE without experts, picks or routed size; an unknown speed);
   - the GPU's compute is unknown;
   - part of the model sits in RAM (the CPU's compute is not known);
   - the machine has no GPU.
   Such a candidate is never chosen on throughput grounds.
7. **What is judged.** With n > 1 the main candidate's `tok_s` is the per-user speed (throughput / n). The minimum
   speed, the soft speed factor, the speed floor of ADR 0016, the Pareto filter and the variants all use it. Each
   candidate carries `throughput`: concurrency, single, per-user and aggregate tok/s, max_concurrency and basis. The
   fallback is judged single-stream: it serves the routed agent requests the main model hands over, one chain at a
   time.

## Consequences

- An operator with many users gets a model whose per-user speed holds under that load. Usually that means a
  model that batches well and fits the KV cache of all sequences.
- The figures are estimates with documented constants (uniform routing, compute efficiency 0.4, the data-sheet
  table). Own measurements under load are a follow-up; until then the single-stream calibration is the only
  correction.
- The workstation check (`docs/evaluation/concurrency-check.md`) lists the pick and the place of qwen4-35b-a3b at
  concurrency 1 and 16.
