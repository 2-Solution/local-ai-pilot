# 0004 LocalAI knowledge: the capability layer

Status: accepted 2026-12-25

## Context

The LocalAI gallery classifies its models with tags (`coding`, `function-calling`, `long-context`, `reasoning`, ...),
config facts (context size, backend) and descriptions. The operator asked that this knowledge be used as far as possible
and combined sensibly with the other sources, and in particular that a model only LocalAI classifies for a use case
still counts.

Existing software checked: whichllm and llmfit derive abilities from names and model cards only; none combines a
runtime's curated classification with benchmark evidence. Hugging Face model cards carry vendor claims
(`pipeline_tag`, free text) without a trust model.

## Decision

- A new kind `capability`: entries `{model, capability, value: has|absent|unknown, origin, evidence, sourceUrl}`. The
  gallery connector delivers `catalog` and `capability`.
- Two layers. (1) **Capability fit**: all evidence is merged per ability by origin rank own (tool probe) > independent
  (e.g. BFCL ≥ 50 on the common scale shows tools) > curated (gallery tags via the configurable tag table
  `Capabilities:Tags`, config context ≥ 32k shows `long`) > vendor (description) > heuristic (name). Credit per ability:
  own/independent/curated 1.0, name 0.8, vendor 0.5 + 0.5 × `VendorCapabilityWeight`, unknown 0.25 ×
  (1 − `UnknownAbilityPenalty`), absent 0. Unknown is not absent: never an exclusion. A model that shows none of the use
  case's abilities ranks below those that do, unless a benchmark knows it. (2) **Quantitative**: benchmarks (ADR 0002).
- **Only LocalAI says so**: when the leading ability of a use case is shown only by a gallery tag and no benchmark of
  that use case knows the model, its general score counts plus `CuratedCapabilityBonus` (5, capped), confidence low,
  and the explanation says "Only the LocalAI gallery classifies this model for <use case>" with the gallery link.
- **Conflict**: when the gallery tag says yes but the use case's own benchmarks are more than 5 points below the model's
  general level, the benchmark decides; both signals are shown (`capability_conflict`).
- The tool probe overrides every other evidence for `tools`.

## Consequences

- A new LocalAI tag needs no release: add it to `Capabilities:Tags`.
- The first numbers (unknown credit 0.5) let a model that shows nothing tie a dedicated coder; the prior of 0.25 keeps
  aipc's original behaviour that only what shows counts fully.
