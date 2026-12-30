<p align="center"><img src="docs/assets/localai-wizard-icon.svg" width="128" alt="LocalAI-Wizard icon"></p>
<h1 align="center">LocalAI-Wizard</h1>
<p align="center"><b>The wizard for your local AI.</b> The right local model for every machine and use case — explained, with sources, switched safely.</p>
<!-- languages -->
<p align="center"><b>English</b> · <a href="docs/i18n/README.de.md">Deutsch</a> · <a href="docs/i18n/README.es.md">Español</a> · <a href="docs/i18n/README.fr.md">Français</a> · <a href="docs/i18n/README.it.md">Italiano</a> · <a href="docs/i18n/README.pt-BR.md">Português (Brasil)</a> · <a href="docs/i18n/README.nl.md">Nederlands</a> · <a href="docs/i18n/README.pl.md">Polski</a> · <a href="docs/i18n/README.tr.md">Türkçe</a> · <a href="docs/i18n/README.ru.md">Русский</a> · <a href="docs/i18n/README.zh-CN.md">简体中文</a> · <a href="docs/i18n/README.ja.md">日本語</a> · <a href="docs/i18n/README.ko.md">한국어</a></p>
<!-- /languages -->
<p align="center">
  <a href="https://github.com/2-Solution/localai-wizard/actions/workflows/ci.yml"><img src="https://github.com/2-Solution/localai-wizard/actions/workflows/ci.yml/badge.svg" alt="CI status"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue.svg" alt="License: Apache-2.0"></a>
  <img src="https://img.shields.io/badge/.NET-10_LTS-512BD4.svg" alt=".NET 10 LTS">
  <a href="https://github.com/mudler/LocalAI"><img src="https://img.shields.io/badge/works_with-LocalAI-2ea44f.svg" alt="Works with LocalAI"></a>
</p>
<p align="center"><a href="https://www.2solution.de"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/assets/2solution-logo-dark.svg"><img src="docs/assets/2solution-logo.svg" height="36" alt="2Solution GmbH"></picture></a><br><sub>A project by <a href="https://www.2solution.de">2Solution GmbH</a> · Works with LocalAI; not affiliated with the LocalAI project.</sub></p>

LocalAI-Wizard is **LocalAI optimization** as a service: it finds the **best local LLM for your hardware** and for what
you do, explains why, and switches to it safely. You pick your use cases (programming, legal, research, office,
support, creative, data). LocalAI-Wizard reads what your self-hosted inference system can install (GGUF models for
llama.cpp, vLLM, MLX, ...), checks what fits into your GPU and RAM — KV cache included — and runs fast enough, weighs
independent benchmarks, the LocalAI gallery's own classification, your own run statistics and your ratings, and
proposes a **main model** and a large **fallback model** (model selection and recommendation with sources). Every value
in a proposal names its source, a link, a date and how much it was trusted. When you agree, it switches the models
safely: download first, load, then switch, and back to the old setup if anything fails.

It has an HTTP API (with Swagger UI) and no user interface of its own.

- [Why LocalAI-Wizard?](#why-localai-wizard)
- [How it works](#how-it-works)
- [Quick start](#quick-start)
- [API](#api)
- [Kinds of sources](#kinds-of-sources)
- [Write your own source](#write-your-own-source)
- [Works with LocalAI](#works-with-localai)
- [Configuration](#configuration)
- [Storage](#storage)
- [Resilience and health](#resilience-and-health)
- [Logging](#logging)
- [Weighting](#weighting)
- [Data sources and licenses](#data-sources-and-licenses)
- [Used in the 2Solution AI Platform Center](#used-in-the-2solution-ai-platform-center)
- [Development](#development)
- [Research behind the design](#research-behind-the-design) (and [prior art](#prior-art--acknowledgements))
- [License](#license)

<p align="center"><img src="docs/assets/how-it-works.svg" width="900" alt="How LocalAI-Wizard works: the catalog of the inference system, benchmark sources and LocalAI's own classification flow into LocalAI-Wizard; it checks memory and speed on this machine, scores the models per use case and proposes a main and a fallback model with sources; after approval it downloads, loads and switches them safely, with rollback."></p>

<!-- why -->
## Why LocalAI-Wizard?

| | **LocalAI-Wizard** | [whichllm](https://github.com/Andyyyy64/whichllm) | [llmfit](https://github.com/AlexsJones/llmfit) | [localllm-advisor](https://github.com/localllm-advisor/localllm-advisor) | [llmrank](https://github.com/cholf5/llmrank) | [localmodel.run](https://localmodel.run) |
|---|:---:|:---:|:---:|:---:|:---:|:---:|
| Hardware fit (memory, quantization) | ✅ | ✅ | ✅ | ✅ | ❌ | ✅ |
| Architecture-aware speed and KV cache (MoE, MLA, hybrid) | ✅ | ✅ | ✅ | 🔶 | ❌ | 🔶 |
| Benchmarks merged on one common scale | ✅ | ✅ | 🔶 | 🔶 | ❌ | ❌ |
| Domain use cases (legal, medical, support, …) | ✅ | ❌ | 🔶 | 🔶 | 🔶 | 🔶 |
| Source link and date for every value | ✅ | 🔶 | ❌ | ❌ | ✅ | ❌ |
| Cross-source consensus check (gross errors only) | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Pluggable sources via an open protocol (Every Eval Ever) | ✅ | ❌ | ❌ | 🔶 | ❌ | ❌ |
| LocalAI gallery as the catalog | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Install and safe switch (load → warm-up → switch, cancel, back) | ✅ | 🔶 | 🔶 | ❌ | ❌ | ❌ |
| Main model plus a large fallback | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Own measurements recalibrate | ✅ | 🔶 | ✅ | 🔶 | ❌ | ❌ |
| Tool-call probe against the real runtime | ✅ | ❌ | ✅ | ❌ | ❌ | ❌ |
| User ratings count | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| Daily check → suggested actions | ✅ | ❌ | ❌ | ❌ | ❌ | ❌ |
| REST API with Swagger, as a service | ✅ | ❌ | 🔶 | 🔶 | ❌ | ❌ |
| Configurable weights | ✅ | 🔶 | 🔶 | ❌ | ❌ | ❌ |

<sub>✅ yes · 🔶 partly · ❌ no. Compared on 25.12.2026 from each project's public code and docs; these projects inspired parts of LocalAI-Wizard (see [Prior art](#prior-art--acknowledgements)) — corrections welcome via issue.</sub>
<!-- /why -->

## How it works

```
   +--------------------+        catalog, installed models,        +------------------------------+
   |  Inference system  | <--------  download / load / switch ---- |                              |
   |  (LocalAI)         | ---------  gallery: tags, sizes, files -> |                              |
   +--------------------+                                          |        LocalAI-Wizard        |
                                                                   |                              |
   +--------------------+        Source Protocol v1                |  1 lineage   6 use-case score |
   |  Sources           | ---------  benchmarks (Every Eval Ever), | 2 hard filters 7 final score |
   |  Epoch AI, LMArena,|            capabilities, metadata,       |  3 memory    8 tool probe    |
   |  BFCL, Hugging Face|            name mappings, measurements ->|  4 speed     9 Pareto        |
   |  your own ...      |                                          |  5 evidence  10 keep/switch  |
   +--------------------+                                          +------------------------------+
                                                                       ^                  |
                                    use cases, apply, ratings          |                  | proposal + why,
                                                                       |                  v findings
                                                                   +------------------------------+
                                                                   |  Caller, e.g. aipc (the 2Solution  |
                                                                   |  AI Platform Center) or curl  |
                                                                   +------------------------------+
```

The proposal is computed in ten steps (details and every number in [ADR 0002](docs/adr/0002-selection-and-scoring.md)):

1. **Lineage.** Each catalog entry is traced to the model it is built from (Hugging Face `base_model`, at most five
   hops): a GGUF quantization of `Qwen/Qwen3-32B` is the same model as `Qwen/Qwen3-32B`, a fine-tune is a relative.
2. **Hard filters.** Speech and embedding models, base models, merges, too small a context, models rated "not good"
   for this set of use cases are dropped.
3. **Memory.** Weights + KV cache of the context + compute buffers must fit into 85 % of the GPU memory (or the RAM
   on a CPU machine). The architecture decides ([ADR 0013](docs/adr/0013-architecture-aware-fit-and-speed.md)): every
   expert of a MoE is resident; only attention layers hold a KV cache (hybrid linear-attention/Mamba models need far
   less), MLA keeps one small latent per layer, sliding-window layers are capped at the window; vision projectors and
   MTP heads add memory. A tight model is tried with a q8_0 KV cache and a smaller context (down to 8k) before a weaker
   one is chosen; a main model may spill into RAM only if it stays fast enough *and* no model fully on the GPU comes
   within the switch margin of it (the result names the split and the load settings). vLLM/transformers entries
   without a quantization label are sized as BF16 and never spill. The fallback may use the whole GPU and RAM; one that fits only with the main
   model unloaded is marked `unloads_main` ([ADR 0016](docs/adr/0016-memory-rules-and-variants.md)).
4. **Speed.** Tokens per second follow the bytes a token reads over the memory bandwidth: the active weights (a MoE
   reads only its picked experts, attention and shared parts) plus the KV cache, with experts that do not fit the GPU
   offloaded to RAM first, extra costs for GPU/CPU and multi-GPU splits and MoE routing. A model whose active size
   nothing tells gets *no* number (speed unknown) instead of a guess. The rules are checked against 18 recorded
   llama.cpp measurements (median error ×1.13, worst ×1.44) and calibrated per architecture with speeds measured on
   this machine. Below 5 tok/s a model is out; below 8 it loses points.
5. **Evidence.** Benchmark values are looked up by evidence tier: the model itself (direct, 100 %), its base model
   (60 %), another variant (55 %), another size of the same line (22-40 %), self-reported by the vendor (at most 40 %).
   Old leaderboards are capped and lose 12 % per newer generation of the family.
6. **Use-case score.** Every benchmark is mapped onto one common 0-100 scale (fitted against the anchor benchmark, at
   least 8 shared models). Each use case is a weighted mean of its benchmarks.
7. **Final score.** `quality = (benchmark × √coverage × tier weight + size term) × (1 − quantization penalty)`, plus an
   estimate from the catalog's tags and the size for the part no benchmark covers, plus own run statistics, times a
   speed factor.
8. **Tool probe.** Five real tool calls through your runtime: a model whose tool calls break is never the fallback.
9. **Pareto.** A model that another one beats on quality, speed and memory together is dropped.
10. **Keep or switch.** What runs stays unless a candidate is better by at least 10 points (20 if you rated the running
    one "good"). A gain that rests only on estimates never switches away on its own. When the decision is **close**
    (other candidates within 3 points that are materially better on one axis: at least 1.5× faster while the
    recommendation runs below 20 tok/s, or at least 10 quality points), the proposal
    says `close_call` and offers up to three labelled variants - e.g. *fastest*, *balanced*, *most accurate* - with
    their numbers and trade-offs; the recommendation stays marked, you pick one. A clear decision has no variants.

**What LocalAI knows counts.** The LocalAI gallery tags its models (`coding`, `function-calling`, `long-context`,
`reasoning`, ...). LocalAI-Wizard reads those tags as *curated* capability evidence and merges them with everything else
by trust: own measurements (tool probe) > independent benchmarks (e.g. BFCL shows tool calling) > LocalAI's tags and
configs > the vendor's description > the model name. An ability nobody mentions is *unknown*, not absent: a small
penalty, never an exclusion. When **only LocalAI** says a model suits a use case and no benchmark of that use case knows
it, the model gets its general score plus a capped bonus (5 points), with confidence "low", and the explanation says
so with a link to the gallery entry. When LocalAI's tag and the use case's benchmarks disagree, the benchmark decides and
both are shown.

### A worked example

Use case *programming*, one 24 GB GPU. Two candidates fit (numbers rounded):

| | coder-a-30b (Q4_K_M) | coder-b-24b (Q4_K_M) |
|---|---|---|
| Evidence | SWE-bench Verified, Aider Polyglot, Terminal-Bench (Epoch AI, direct) | only the Epoch Capabilities Index; LocalAI tags it `coding` |
| Use-case value / coverage | 62 / 0.75 | 58 (general) / 0.07 |
| Benchmark part | (62 × √0.75 × 1.0 + 2.5) × 0.95 = **53.3** | (58 × √0.07 × 1.0 + 2.3) × 0.95 = **16.4** |
| Estimate part (fills the gap) | 55 × 0.6 × (1 − 0.87) = **4.4** | 52 × 0.6 × (1 − 0.26) = **23.1** |
| LocalAI-only bonus | – | **+5** (confidence low) |
| Score | **57.7** | **44.6** |

If coder-b runs today, coder-a is proposed: it is 13 points better (more than the switch margin of 10), and the
proposal lists every value above with its source, link and date. If the gap were 8 points, coder-b would stay.

## Quick start

```sh
docker run -d --name localai-wizard -p 8040:8040 -v localai-wizard:/data \
  -e LOCALAI_WIZARD_API_KEY=change-me-to-a-long-random-key \
  -e Inference__BaseUrl=http://localai:8080 \
  -e Inference__ApiKey=your-localai-key \
  ghcr.io/2-solution/localai-wizard:0.3.0

curl -s localhost:8040/health/ready
curl -s -H "Authorization: Bearer change-me-to-a-long-random-key" -X POST localhost:8040/api/v1/benchmarks/refresh
curl -s -H "Authorization: Bearer change-me-to-a-long-random-key" localhost:8040/api/v1/proposal
```

Without `Inference__BaseUrl` the service still runs: it says "LocalAI gallery not connected", proposes from what it
knows, and refuses to switch (503).

### Coming from LocalAiPilot (up to 0.2.x)

LocalAI-Wizard is the new name of LocalAiPilot ([ADR 0020](docs/adr/0020-the-name-localai-wizard.md)). Change the image to
`ghcr.io/2-solution/localai-wizard` and **keep your data volume**; nothing is moved and the API is the same.

- `LOCAL_AI_PILOT_API_KEY` still works; the log asks you to rename it to `LOCALAI_WIZARD_API_KEY`.
- An existing `local-ai-pilot.db` stays in use under its name; only a new installation creates `localai-wizard.db`.
- A health check that calls `TwoSolution.LocalAiPilot.Host.dll --probe` still works in the image.
- Sources keep `"protocol": "localaipilot-source/1"`: the identifier and the schema `$id`s did not change.
- To change yourself: log filters on `Application` (now `LocalAI-Wizard`), log levels set for the category
  `TwoSolution.LocalAiPilot` (now `TwoSolution.LocalAiWizard`), and the namespaces if you build against the code.

From source: `dotnet run --project src/TwoSolution.LocalAiWizard.Host` (.NET 10 SDK), Swagger UI at
`http://localhost:5000/swagger`.

## API

Every route under `/api/v1` (alias `/api`) and `/sources` needs `Authorization: Bearer <key>` (the key from
`LOCALAI_WIZARD_API_KEY` or `Api:Key`, at least 16 characters). `/health*`, `/swagger`, `/openapi/*.json` and
`/spec/*` are open. JSON uses `snake_case`. Every error is an [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457)
Problem Details answer (`application/problem+json`) with the stable code as `error`, the text as `message` and the
request's `correlation_id`. The full, always current reference is the Swagger UI at **`/swagger`** (two
documents: the service API and the Source Protocol). No API key (of LocalAI, of a source or of the service) is ever
returned or logged.

| Group | Route | What it does |
|---|---|---|
| status | `GET /health/live` | the process answers (no checks; the container health check) |
| | `GET /health/ready` | database, LocalAI and source data, each with status and duration; 503 only when the database fails |
| | `GET /health/startup` | the database is reachable and migrated |
| | `GET /health` | version, catalog and snapshot status (no key) |
| | `GET /api/v1/status` | health plus the stored state |
| | `POST /api/v1/import` | one-time import of a previous state (409 `already_imported`) |
| recommendation | `GET /api/v1/usecases` | the use cases and the abilities each needs |
| | `PUT /api/v1/selection` | select use cases `{"selected": ["programming", "legal"]}` |
| | `GET /api/v1/state` | selection, applied setup, waiting switch, ratings, probe results |
| | `GET /api/v1/proposal` | main + fallback with signals, comparison with what runs, memory graphic, `proposal_id`; on a close call `plan.close_call` and `plan.variants` (label, recommended, numbers, trade-offs). Optional `placement=auto\|gpu\|ram`, `gpu_gb=`, `ram_gb=`, `gpus=0,1` (also on `/findings`, `/check` and as `constraints` in `/apply`); `limits` echoes the effective values; nothing fits: note `no_candidate_for_placement` / `no_candidate_within_limits` |
| switch | `POST /api/v1/apply` | `{"main", "fallback", "who", "proposal_id"}` → 202; 409 `proposal_changed`; 503 `localai_not_connected` / `host_actions_not_configured` |
| | `POST /api/v1/revert` | back to the previous setup |
| | `POST /api/v1/cancel` | cancel a waiting switch |
| | `POST /api/v1/switch/round` | run one switch round now (normally the background loop does) |
| ratings | `POST /api/v1/ratings` | `{"model", "role": "main"/"fallback", "verdict": "good"/"bad", "who"}` |
| | `DELETE /api/v1/ratings/{id}` | remove a rating |
| findings | `GET /api/v1/findings` | the last findings (things that need action) |
| | `POST /api/v1/check` | evaluate the findings now |
| | `POST /api/v1/probe` | run the tool-call probe on an installed model `{"model"}` |
| sources | `GET /api/v1/sources?kind=&origin=` | every source: kinds, origin, weight, enabled, host (default or overridden), last refresh, rows, dropped, errors |
| | `POST /api/v1/sources/validate` | check a URL against the Source Protocol v1 `{"url"}` |
| | `GET /api/v1/benchmarks` | the snapshot: sources, scale fits, unmapped models |
| | `POST /api/v1/benchmarks/refresh` | refresh every enabled benchmark source now |
| settings | `GET /api/v1/settings/weights` | the effective weights (defaults merged with your overrides) |
| protocol | `GET /sources/{id}/manifest`, `/results`, `/models`, `/models/{model}`, `/mappings`, `/measurements`, `/capabilities` | the built-in connectors in Source Protocol v1 form |

A proposal (abridged):

```sh
curl -s -H "Authorization: Bearer $KEY" localhost:8040/api/v1/proposal
```
```json
{
  "usecases": ["programming"],
  "usecase_key": "programming",
  "proposal_id": "p-3f2a91c0",
  "active": { "main": "devstral-24b", "fallback": null },
  "plan": {
    "main": {
      "name": "qwen3-coder-30b-a3b", "quality": 57.7, "confidence": "high", "margin": 13.1, "tok_s": 61.2,
      "speed_confidence": "estimated", "size_gb": 20.4, "abilities": ["code", "long", "tools"], "deciding": "benchmark",
      "signals": [
        { "kind": "benchmark", "source": "epoch", "source_name": "Epoch AI Benchmarking Hub",
          "benchmark": "swe_bench_verified", "raw": 0.51, "value": 63.4,
          "url": "https://epoch.ai/benchmarks/swe-bench-verified", "date": "2026-11-30", "scale_version": "s1:2026-12-25:eci",
          "tier": "direct", "weight": 1.0, "origin": "independent", "use_case_weight": 1.0, "source_weight": 1.0 }
      ]
    },
    "fallback": { "name": "gpt-oss-120b" },
    "notes": ["download_needed"]
  },
  "compare": { "main": { "from": "devstral-24b", "to": "qwen3-coder-30b-a3b", "same": false } }
}
```

Findings, for a daily check by a caller:

```sh
curl -s -H "Authorization: Bearer $KEY" -X POST localhost:8040/api/v1/check
```
```json
{
  "checked": "2026-12-25T06:00:00Z",
  "findings": [
    { "id": "f-better_proposal-8c1d22aa", "fingerprint": "8c1d22aa41f09b7e", "kind": "better_proposal", "severity": "info",
      "title": "A clearly better main model is available",
      "explanation": "qwen3-coder-30b-a3b scores 57.7 against 44.6 (+13.1, margin 10).",
      "usecases": ["programming"], "models": ["qwen3-coder-30b-a3b", "devstral-24b"],
      "action": { "kind": "apply-proposal", "proposal_id": "p-3f2a91c0", "main": "qwen3-coder-30b-a3b" } }
  ]
}
```

The fingerprint stays the same as long as the situation does (same kind, use cases, models, facts), so a caller can
deduplicate. Kinds: `better_proposal`, `fallback_missing`, `fallback_dominated`, `tool_probe_broken`,
`poor_run_stats`, `bad_rating`, `switch_failed`, `switch_stuck`, `refresh_refused`, `snapshot_stale`,
`gallery_not_connected`. Actions: `apply-proposal`, `cancel-switch`, `refresh-benchmarks`, `probe`, `none`.

## Kinds of sources

A source delivers one or more **kinds** of data. The kind says only *what* is delivered; *how much it is trusted*
comes from its **origin** (independent, community, vendor, curated, own) and an optional weight.

| Kind | What it delivers | Document |
|---|---|---|
| `catalog` | installable models (name, files, size, tags, context) | `models` |
| `benchmark` | measured results, in the [Every Eval Ever](https://github.com/evaleval/every_eval_ever) schema | `results` |
| `metadata` | facts about one model: base model, release date, architecture | `models/{id}` |
| `mapping` | other names of a model (leaderboard name → repository) | `mappings` |
| `measurement` | speeds measured on named hardware | `measurements` |
| `capability` | has / absent / unknown per ability, with origin and evidence | `capabilities` |

<p align="center"><img src="docs/assets/sources-and-compatibility.svg" width="900" alt="The sources LocalAI-Wizard combines, grouped by kind and origin (catalog, benchmarks, metadata, mappings, capabilities, own measurements), and LocalAI as the inference server it runs with."></p>

Built-in sources (each can be switched off and pointed at another host):

| Id | Kinds | Origin | Default host | Default |
|---|---|---|---|---|
| `localai-gallery` | catalog, capability | curated | your inference system (`Inference:BaseUrl`) | on |
| `epoch` | benchmark | independent | https://epoch.ai | on |
| `lmarena` | benchmark | community | https://datasets-server.huggingface.co | on |
| `bfcl` | benchmark (frozen) | independent | https://gorilla.cs.berkeley.edu | on, weight 0.5 |
| `huggingface` | metadata | vendor | https://huggingface.co | on |
| `whichllm-tables` | mapping | curated | bundled | on |
| `whichllm` | benchmark (LiveBench copy), mapping, measurement | community | https://raw.githubusercontent.com/Andyyyy64/whichllm/v0.6.11/ | on |
| `overrides` | mapping | curated | bundled + `overrides.json` in the data folder | on |
| `artificial-analysis` | benchmark | independent | https://artificialanalysis.ai | **off** (its terms; needs a key) |

There are no built-in legal or medical leaderboards with usable data: add them as your own sources (below). The
`measurement` kind is read and listed but not yet used in the score (the scenario harness checks the speed rules
against it, ADR 0013). A source that copies another source's benchmark (whichllm's LiveBench) keeps its benchmark id:
per model and benchmark only one value counts, so a mirror is never a second witness in the consensus check.

## Write your own source

A source is anything that answers a few HTTP GETs with JSON — a small web service or just static files (a web server,
GitHub raw, an S3 bucket). The minimal source has two files:

`manifest.json`
```json
{
  "protocol": "localaipilot-source/1",
  "id": "acme-legal-eval",
  "name": "ACME legal evaluation",
  "kinds": ["benchmark"],
  "origin": "independent",
  "license": "CC-BY-4.0",
  "attribution": "ACME Legal Lab, https://example.org/legal-eval (CC BY 4.0)",
  "updated": "2026-12-20"
}
```

`results.json` — a list of Every Eval Ever records (schema 0.3.0, one record per model):
```json
[
  {
    "schema_version": "0.3.0",
    "evaluation_id": "acme-legal-eval/qwen3-32b/1766188800",
    "retrieved_timestamp": "1766188800",
    "source_metadata": { "source_type": "documentation", "source_organization_name": "ACME Legal Lab",
                         "evaluator_relationship": "third_party" },
    "model_info": { "name": "Qwen3-32B", "id": "Qwen/Qwen3-32B",
                    "additional_details": { "deployment_type": "self_deployed", "model_availability": "open_weights" } },
    "eval_library": { "name": "acme-harness", "version": "1.2" },
    "evaluation_results": [
      { "evaluation_name": "LegalBench",
        "source_data": { "dataset_name": "LegalBench", "source_type": "url", "url": ["https://example.org/legal-eval"] },
        "metric_config": { "lower_is_better": false, "min_score": 0, "max_score": 100 },
        "score_details": { "score": 71.5 } }
    ]
  }
]
```

The complete example is in [`examples/static-source`](examples/static-source). The benchmark id comes from
`evaluation_name` (`LegalBench` → `legalbench`), so your values land in the use case that weighs that id (legal, by
default). `evaluator_relationship: "first_party"` marks a vendor's own claim (weighed at most 40 %).

1. **Host** the files so that `<base>/manifest.json` and `<base>/results.json` are reachable over https (LocalAI-Wizard
   asks for `<base>/manifest` first and falls back to `.json`).
2. **Validate**:
   `curl -s -H "Authorization: Bearer $KEY" -H 'Content-Type: application/json' -d '{"url":"https://example.org/legal-eval/"}' localhost:8040/api/v1/sources/validate`
   The report lists per kind the valid items, the dropped ones and the first errors.
3. **Enable** it — in appsettings, an overlay file or an environment variable:
   `Sources__acme-legal-eval__Url=https://example.org/legal-eval/` (optional `Weight`, `ApiKey` or `ApiKeyFile`, `Refresh`).
   No restart needed; `GET /api/v1/sources` shows it with its last refresh.

Errors you may see: `Url must use https (http only for hosts in SourceSettings:AllowHttp)`; `'x' is no built-in source
... an external source needs a Url`; `manifest: $: 'origin' is required`; `results[3]: $.model_info: 'additional_details'
is required` (that record is dropped, the others count); `redirect to another host refused`; `the document is larger
than 200000000 bytes`. A failing source never stops the others: its error is shown, the last good data stays.

The protocol: [`spec/source-protocol.openapi.yaml`](spec/source-protocol.openapi.yaml) and the JSON Schemas in
[`spec/schemas`](spec/schemas) (also served at `/spec/...`).

## Works with LocalAI

<img src="docs/assets/localai-mark.svg" width="48" align="left" alt="LocalAI logo" style="margin-right:12px">

LocalAI-Wizard uses [LocalAI](https://github.com/mudler/LocalAI) as its inference server: the gallery
(`GET /models/available`) is the catalog, downloads run through `POST /models/apply` and `GET /models/jobs/{id}`, the
installed models come from `GET /v1/models`, and the tool-call probe and warm-up use the OpenAI-compatible
`POST /v1/chat/completions`. The provider is set with `Inference:Provider = "localai"` (the default); other inference
systems can be plugged in by implementing `IInferenceSystem`.

Not affiliated with the LocalAI project; LocalAI and its logo belong to their owners and are shown only to say what
LocalAI-Wizard works with.

## Configuration

The short `appsettings.json`:

```json
{
  "Inference": { "Provider": "localai", "BaseUrl": null, "ApiKey": null },
  "Sources": {
    "localai-gallery":     { "Enabled": true },
    "epoch":               { "Enabled": true,  "Url": null },
    "lmarena":             { "Enabled": true,  "Url": null },
    "bfcl":                { "Enabled": true,  "Url": null, "Weight": 0.5 },
    "huggingface":         { "Enabled": true,  "Url": null },
    "whichllm-tables":     { "Enabled": true,  "Url": null },
    "whichllm":            { "Enabled": true,  "Url": null },
    "overrides":           { "Enabled": true },
    "artificial-analysis": { "Enabled": false, "Url": null, "ApiKey": null }
  },
  "Weights": {}
}
```

- **Sources** is a dictionary keyed by source id. A built-in id with `Url: null` uses its default host; a `Url`
  replaces the host and keeps the connector's paths (a mirror or proxy); `Endpoints` override named hosts
  (`huggingface`: `api`, `lmarena`: `datasets`). `localai-gallery` reads your inference system unless it has a `Url`.
  Any other id is an external Source Protocol source and needs a `Url`. `Enabled: false` switches any source off.
- **Optional settings** (defaults shown; every value in
  [`appsettings.Weights.example.json`](src/TwoSolution.LocalAiWizard.Host/appsettings.Weights.example.json)):
  `Api:Key` (or `LOCALAI_WIZARD_API_KEY`, required, ≥ 16 characters) ·
  `Inference:GalleryRefresh` 00:30:00, `TimeoutSeconds` 20, `WarmupTimeoutSeconds` 900, `CloudModels` "" (comma list
  of cloud models that are never candidates) ·
  `SourceSettings:OverlayDir` null, `AllowHttp` [] (hosts allowed over plain http), `TimeoutSeconds` 120, `MaxBytes`
  200000000, `DefaultRefresh` 7.00:00:00 ·
  `HostActions:BaseUrl` null, `Key` null (default: the service key), `TimeoutSeconds` 200 (the machine actions of the
  caller: machine, active models, run statistics, set default / fallback, placement) ·
  `Chain:Name` claude-cloud-routed, `TemplateFile` null · `Data:Dir` /data · `Swagger:Enabled` true ·
  `Database:Provider` sqlite, `ConnectionString` null, `ConnectionStringFile` null, `ImportFiles` true (see
  [Storage](#storage)).
- **Environment variables** use `__` for `:` — `Inference__BaseUrl`, `Sources__epoch__Enabled=false`,
  `Weights__Ranking__SwitchMargin=15`.
- **Overlay folder**: every `*.json` in `SourceSettings:OverlayDir` is merged over appsettings (by key, so by source id)
  and watched; drop a file in to add or change a source without touching the image. Order: appsettings.json <
  appsettings.{Environment}.json < overlay folder < environment variables < command line.
- Invalid settings are refused with their path (`Sources:my-lab: ... needs a Url`); after a reload the last valid
  configuration stays and the error shows in `GET /api/v1/sources`.

## Storage

State, history, ratings, the pending switch, source snapshots, source status and the daily checks live in a database
through Entity Framework Core ([ADR 0011](docs/adr/0011-persistence-ef-core.md)):

- **SQLite** (default): `localai-wizard.db` in `Data:Dir`, nothing to set up (an existing `local-ai-pilot.db` stays in use).
- **PostgreSQL**: `Database__Provider=postgres` and `Database__ConnectionStringFile=/run/secrets/localai-wizard-db`
  (or `Database__ConnectionString`); snapshots and findings are stored as `jsonb`.

Migrations run at start. The JSON files of earlier versions (`state.json`, `snapshot.json`, `metadata.json`,
`findings.json`) are imported once and renamed to `*.imported`. The last 5 snapshots and 30 daily checks are kept.

## Resilience and health

- **Outbound calls** (LocalAI, sources, host actions) go through Microsoft.Extensions.Http.Resilience: retries with
  backoff for GET only (an install or a switch is never repeated), a circuit breaker, attempt and total timeouts per
  client (LocalAI 16 / 40 minutes for the warm-up, sources 3 / 8, host actions 4 / 10). Override with the
  `Resilience:{LocalAi|Sources|HostActions}` sections (the `HttpStandardResilienceOptions` shape), switch off with
  `Resilience__Enabled=false`.
- **Health** ([ADR 0014](docs/adr/0014-health-resilience-problem-details.md)): `/health/live` for liveness (the image's
  `HEALTHCHECK`), `/health/startup` for the database migration, `/health/ready` for readiness. Readiness is
  `Degraded` (still 200) while LocalAI is unreachable or no snapshot exists yet, and `Unhealthy` (503) only when the
  database fails. Answers never contain a connection string or a key. Without curl in the image a compose
  healthcheck uses the binary itself: `dotnet TwoSolution.LocalAiWizard.Host.dll --probe /health/ready`.

## Logging

Structured logs ([ADR 0010](docs/adr/0010-logging.md)) as compact JSON on the console, one event per line, each with
`Application`, `Version`, `Environment` and - for requests - the `CorrelationId`. Send `X-Correlation-Id` with a
request to follow it through the log (it is echoed in the response); background rounds carry a `RunId`. Keys, tokens,
Authorization headers, request bodies and prompts are never logged.

Levels and sinks come from the `Serilog` section, so environment variables are enough:

```bash
Serilog__MinimumLevel__Default=Debug                               # everything, including each LocalAI call
Serilog__MinimumLevel__Override__TwoSolution.LocalAiWizard=Debug    # only LocalAI-Wizard's own categories
# a rolling file next to the console
Serilog__WriteTo__1__Name=File
Serilog__WriteTo__1__Args__path=/data/logs/localai-wizard-.log
Serilog__WriteTo__1__Args__rollingInterval=Day
Serilog__WriteTo__1__Args__formatter="Serilog.Formatting.Compact.CompactJsonFormatter, Serilog.Formatting.Compact"
```

## Weighting

Every weight has a default in code and can be overridden in the `Weights` section (validated, reloaded without
restart, shown by `GET /api/v1/settings/weights`, every default listed in
[`appsettings.Weights.example.json`](src/TwoSolution.LocalAiWizard.Host/appsettings.Weights.example.json)):

- `Origins` — trust per origin: independent 1.0, community 0.7, vendor 0.4, own 1.0, curated 0 (curated sources only
  name and classify models). A source's own `Weight` can only lower it.
- `UseCases.<id>.Benchmarks` — which benchmark ids make up a use case, and how much each counts (0 removes one).
  `UseCases.<id>.Abilities` — which abilities a use case needs (capability fit). New use cases and new benchmark ids
  (from your own sources) can be added.
- `Signals` — `EstimateTrust` 0.6 (how much a tag-and-size estimate counts while benchmarks exist),
  `SizeTermPerDoubling` 0.5, run statistics (`MinRuns` 20, `RunOkMin` 0.8, `RunGoodMin` 0.95, `RunGoodBonus` 2,
  `RunMaxPenalty` 30), `RatingVeto` true, `RecentBonus` 3 / `FairlyRecentBonus` 1.5, `FlakyToolPenalty` 5,
  `UnknownToolsPenalty` 5, `CuratedCapabilityBonus` 5, `VendorCapabilityWeight` 0.3 (a vendor's claim of an ability
  counts 0.5 + 0.5 × this), `UnknownAbilityPenalty` 0.5 (an unknown ability counts 0.25 × (1 − this)).
- `Quantization` — the quality penalty per quantization (Q4_K_M 0.05, Q8_0 0.01, IQ2 0.35, ...).
- `Selection:Placement` — `auto` (default; the main model on the GPU and, by the memory rules, RAM), `gpu` (fully on the
  GPU), `ram` (RAM only, the GPU left free; the fallback then RAM-only too). `Resources` — `GpuGb`, `RamGb` (null = all;
  above the machine clamped), `Gpus` (GPU indexes, null = all): the most the models may take, every budget included.
  Both can be overridden per request ([ADR 0016](docs/adr/0016-memory-rules-and-variants.md)); nothing is relaxed
  silently.
- `Selection:Concurrency` (default 1) and `Selection:ConcurrencyByUseCase` (use case → count, the highest selected one
  wins): the parallel requests to expect. Above 1 the main model is judged by the speed each user sees under that load:
  batched throughput (a MoE's touched experts, every sequence's KV cache, bounded by the GPU's compute) divided by the
  requests; requests beyond the KV cache's `max_concurrency` wait. No batching gain is assumed when the shape, the GPU's
  compute or a RAM part leaves it unknown. Per request `concurrency=`; the proposal shows single, per-user and aggregate
  tok/s in `plan.main.throughput` ([ADR 0017](docs/adr/0017-throughput-under-parallel-requests.md)).
- `Hardware` — the RAM bandwidth of every RAM/CPU speed estimate: a measured `RamBwGbs` wins; else `RamMts` × 8 B ×
  `RamChannels`, capped by `CpuMaxRamBwGbs`, × `RamReadEfficiency` (0.7); unknown → 180 GB/s, reported as assumed
  (`ram_bandwidth.source` in the proposal). The host's detection fills what is empty; per request `ram_bw_gbs`,
  `ram_mts`, `ram_channels`, `cpu_max_ram_bw_gbs`.
  `Hardware:BackendRamOverheadGb` — host RAM a backend process takes besides the model's part in RAM (defaults: llama-cpp
  1 GB, vllm 30 GB from a measured reference, transformers 4 GB). It counts against the RAM budget and the RAM limit,
  never the GPU, and appears as `placement.ram_overhead_gb` with its source. A host-measured value (anonymous + shared
  memory, never page cache) wins ([ADR 0016](docs/adr/0016-memory-rules-and-variants.md)).
- `Ranking` — `SwitchMargin` 10, `GoodMargin` 10, `MinTokPerSec` 5, `SoftSpeedTokPerSec` 8; memory rules
  ([ADR 0016](docs/adr/0016-memory-rules-and-variants.md)): `MainMayUseRam` true, `RamSpillPenalty` 0,
  `FallbackMayUnloadMain` true, `FallbackUnloadPenalty` 5, `KvCacheQ8` true, `MinContextTokens` 8192 (fine-tune discount: `Signals:DerivativeDiscount` 0.15);
  close calls: `CloseCallMargin` 3, `MaxVariants` 3, `CloseCallSpeedRatio` 1.5, `CloseCallComfortTokPerSec` 20,
  `CloseCallQualityGap` 10, `CloseCallSizeRatio` 1.5; `MinSpeedVsLessRamPercent` 50 (a candidate using RAM must reach
  this share of the speed of the best candidate needing less RAM, else it is dropped as
  `slower_than_less_ram_alternative` and listed in `plan.filtered`; per request `min_speed_vs_less_ram_percent`);
  ranked proposals ([ADR 0018](docs/adr/0018-ranked-proposals.md)): `FallbackQualityGap` 0 (a fallback must beat the
  main model on quality by this much, else it is dropped as `fallback_not_better_than_main`; per request `proposals`
  asks for ranked alternatives of the main model, 1-10, always on from 2).
- `Anchors` (eci, lmarena_overall, aa_intelligence_index) and `FrozenCaps` (lmarena 82, bfcl 78).
- `Consensus` — the cross-source consensus check ([ADR 0012](docs/adr/0012-consensus-check.md)). A value counts as an
  error of its source only when it is **fundamentally wrong, not merely different**: at least `MinSources` (3) other
  sources measured the same model in the same capability dimension (general, code, tools, long, ...), at least
  `Majority` (0.67) of them agree on the other side, and the gap is gross — robust z ≥ `MinRobustZ` (3.5, median and
  MAD of the others) *and* ≥ `MinPointGap` (25 points on the 0–100 scale). Such a value is excluded (`Mode`
  `"exclude"`; `"downweight"` keeps it at `DownweightFactor` 0.25); moderate disagreement keeps full weight. The only
  value a use case has is never excluded, only downweighted. A LocalAI tag or vendor claim of an ability stops counting
  when ≥ `Majority` of at least `CapabilityMinBenchmarks` (2) benchmarks of that ability place the model in the bottom
  quartile (`WeakBelow` 40). Explanations name each such value, `GET /api/v1/sources` counts them per source, and a
  source excluded at `SourceFindingRate` (0.2) or more becomes the finding `source_suspect`. `Enabled: false` turns
  the check off.
- `Capabilities:Tags` — the LocalAI tag → ability table (`"law": "reasoning,long"` adds a tag, `"coding": ""` removes one).

Each signal in a proposal shows the weights that applied to it (`use_case_weight`, `source_weight`, `weight`).

## Data sources and licenses

| Source | License | Use |
|---|---|---|
| [Epoch AI Benchmarking Hub](https://epoch.ai/benchmarks) | CC BY 4.0 | fetched; attributed per value |
| [LMArena](https://lmarena.ai) (leaderboard dataset on Hugging Face) | CC BY 4.0 | fetched; attributed per value |
| [Berkeley Function Calling Leaderboard](https://gorilla.cs.berkeley.edu/leaderboard.html) | Apache-2.0 | fetched (frozen since 2025-12) |
| [Hugging Face Hub](https://huggingface.co) model metadata | per repository | fetched (base model, dates, config) |
| [LocalAI gallery](https://github.com/mudler/LocalAI) | per model | read from your inference system |
| [whichllm](https://github.com/Andyyyy64/whichllm) name table `aa_names.json` | MIT | bundled (`Bundled/whichllm`) |
| [whichllm](https://github.com/Andyyyy64/whichllm) data, release v0.6.11 (source `whichllm`) | MIT | fetched: its copy of [LiveBench](https://livebench.ai) (global average, raw, with LiveBench's link and date), the name table, the llama.cpp reference-model speed runs; **never** its Artificial Analysis-derived values, hand estimates or curated vision blend |
| [Every Eval Ever](https://github.com/evaleval/every_eval_ever) schema | MIT | bundled (`spec/schemas/eee`) |
| [Artificial Analysis](https://artificialanalysis.ai) | its terms | off by default; enable only if your use is allowed |

Concepts adopted from whichllm, llmfit and llmrank (all MIT; no code copied besides the whichllm name table) are
credited in [NOTICE](NOTICE) and ADR 0002. The test fixtures contain
excerpts of Epoch AI, LMArena (CC BY 4.0) and BFCL (Apache-2.0) data.

## Used in the 2Solution AI Platform Center

LocalAI-Wizard runs as an internal service of the 2Solution AI Platform Center (aipc): the center's use-case page shows
the proposal with every signal, applies it on request, and asks LocalAI-Wizard once a day (`POST /api/v1/check`) whether
something better exists; each finding becomes a suggested action there. A UI built on LocalAI-Wizard follows the style
guide of its product — inside the AI Platform Center that is aipc's `docs/STYLE-GUIDE.md` (aipc ADR 0034).
LocalAI-Wizard itself has no UI; if it ever gets one, it ships `docs/STYLE-GUIDE.md` first.

## Library

`TwoSolution.LocalAiWizard` (NuGet, ADR 0019) is the whole engine as a library: options, outbound HTTP with
resilience handlers, adapters behind ports, use cases and the background loops. An application embeds it with one
call - the same composition the service itself runs:

```csharp
services.AddLocalAiWizard(configuration);          // everything below the HTTP pipeline
// then inject the use cases you need, e.g.:
//   ProposeUseCase   - the proposal for the selected use cases
//   ApplyUseCase     - download, load, switch (wakes SwitchLoop)
//   StatusUseCase    - health plus the stored state
```

The package references Abstractions, Domain, Application and Infrastructure; the Host is not among them (an
architecture test enforces it). Configuration is the service's own (`appsettings.json` plus the overlay folder);
see [Configuration](#configuration).

## Client

`TwoSolution.LocalAiWizard.Client` (NuGet) is a typed HTTP client for a running service. It references only
Abstractions - the contract records are the wire format (snake_case JSON) - and throws `LocalAiWizardApiException`
with the HTTP status, the stable `error` code and the `message` for every non-success answer:

```csharp
using var client = new LocalAiWizardClient("https://wizard.example.org", apiKey);

var proposal = await client.GetProposalAsync(new ConstraintsRequest("ram", ramGb: 8));
await client.SelectUseCasesAsync(["legal", "programming"]);
var pending  = await client.ApplyAsync(new ApplyRequest(ProposalId: proposal.ProposalId));
```

Methods: `GetUseCasesAsync`, `GetStateAsync`, `GetStatusAsync`, `SelectUseCasesAsync`, `GetProposalAsync`,
`GetFindingsAsync`, `ApplyAsync`, `RevertAsync`, `CancelAsync`, `RateAsync`, `UnrateAsync`, `GetBenchmarksAsync`,
`RefreshBenchmarksAsync`, `GetSourcesAsync`, `GetWeightsAsync`. A client can also be built over a caller-owned
`HttpClient` (factory, resilience, diagnostics): `new LocalAiWizardClient(http, baseAddress, apiKey)`.

## Development

```sh
dotnet build LocalAiWizard.slnx
dotnet test --solution LocalAiWizard.slnx       # unit, API, architecture and scenario tests
```

Five layers (Abstractions, Domain, Application, Infrastructure, Host) with a real `Startup.cs`; the layer rules are
tested with ArchUnitNET. Tests use xUnit v3, Shouldly, NSubstitute and `WebApplicationFactory`. Decisions are recorded
in [`docs/adr`](docs/adr/0000-index.md). Rules for contributors and agents: [CLAUDE.md](CLAUDE.md).

How good the picks are: the scenario comparison against the leaderboards on 15 machine profiles × 12 use-case sets
([report](docs/evaluation/scenario-report.md), [rounds and accepted outliers](docs/evaluation/scenario-fixes.md)) and
a comparison with other tools on the same profiles ([public subset](docs/evaluation/comparison-report.md): the
scenarios where LocalAI-Wizard's pick is at least as good as whichllm's and llmfit's).

## Research behind the design

The rules of LocalAI-Wizard follow published research on running and evaluating language models. Each entry links to the
source and names the design decision it supports. All links were checked on 25.12.2026.

### Speed: decoding is bound by memory bandwidth
- Yuan et al., *LLM Inference Unveiled: Survey and Roofline Model Insights* (2024) – https://arxiv.org/abs/2402.16363
  → token generation reads the weights once per token, so tok/s ≈ bandwidth / bytes read; the speed estimate and the GPU/RAM split.
- Kwon et al., *Efficient Memory Management for Large Language Model Serving with PagedAttention* (vLLM, 2023) – https://arxiv.org/abs/2309.06180
  → KV cache as the second large memory consumer; backend differences (vLLM reserves memory up front).
- Leviathan et al., *Fast Inference from Transformers via Speculative Decoding* (2022) – https://arxiv.org/abs/2211.17192
  → draft/MTP heads only speed up decoding if the backend uses them; otherwise they only cost memory.

### Memory: the KV cache depends on the attention type
- Shazeer, *Fast Transformer Decoding: One Write-Head is All You Need* (MQA, 2019) – https://arxiv.org/abs/1911.02150
- Ainslie et al., *GQA: Training Generalized Multi-Query Transformer Models from Multi-Head Checkpoints* (2023) – https://arxiv.org/abs/2305.13245
  → KV size scales with the number of KV heads, not attention heads: `2·layers·kv_heads·head_dim·ctx·bytes`.
- DeepSeek-AI, *DeepSeek-V2* (Multi-head Latent Attention, 2024) – https://arxiv.org/abs/2405.04434
  → MLA compresses the KV cache; such models need far less context memory.
- Jiang et al., *Mistral 7B* (sliding-window attention, 2023) – https://arxiv.org/abs/2310.06825 ·
  Gemma Team, *Gemma 2* (interleaved local/global attention, 2024) – https://arxiv.org/abs/2408.00118
  → the KV cache of windowed layers is capped by the window.
- Gu & Dao, *Mamba* (2023) – https://arxiv.org/abs/2312.00752 · Lieber et al., *Jamba* (hybrid Transformer–Mamba, 2024) – https://arxiv.org/abs/2403.19887
  → only the attention layers of hybrid models hold a KV cache; SSM state is constant.

### Mixture of Experts: total size for memory, active size for speed
- Fedus et al., *Switch Transformers* (2021) – https://arxiv.org/abs/2101.03961 · Jiang et al., *Mixtral of Experts* (2024) – https://arxiv.org/abs/2401.04088
  → only the routed experts are computed per token: speed follows the active parameters, memory the total.
- Eliseev & Mazur, *Fast Inference of Mixture-of-Experts Language Models with Offloading* (2023) – https://arxiv.org/abs/2312.17238
  → experts can live in RAM while attention stays on the GPU; the expert-offload placement and its speed.

### Quantization: how much quality a smaller format costs
- Frantar et al., *GPTQ* (2022) – https://arxiv.org/abs/2210.17323 · Lin et al., *AWQ* (2023) – https://arxiv.org/abs/2306.00978
- Dettmers & Zettlemoyer, *The case for 4-bit precision: k-bit Inference Scaling Laws* (2022) – https://arxiv.org/abs/2212.09720
  → around 4 bit is the sweet spot of size vs. quality.
- Huang et al., *An empirical study of LLaMA3 quantization: from LLMs to MLLMs* (2024) – https://arxiv.org/abs/2404.14047
  → losses grow sharply below 4 bit; the graded quantization penalty (Q3 small, Q2/IQ1 large).
- llama.cpp k-quants and their perplexity measurements – https://github.com/ggml-org/llama.cpp/pull/1684 · https://github.com/ggml-org/llama.cpp/blob/master/tools/quantize/README.md

### Benchmarks: what they measure and where they mislead
- Liang et al., *Holistic Evaluation of Language Models* (HELM, 2022) – https://arxiv.org/abs/2211.09110
  → no single score: use-case-specific benchmarks and weights.
- Jimenez et al., *SWE-bench* (2023) – https://arxiv.org/abs/2310.06770 · Patil et al., Berkeley Function Calling Leaderboard – https://gorilla.cs.berkeley.edu/leaderboard.html
  → coding and tool calling are measured separately; the fallback needs tool calls.
- White et al., *LiveBench: A Challenging, Contamination-Limited LLM Benchmark* (2024) – https://arxiv.org/abs/2406.19314 ·
  Xu et al., *Benchmark Data Contamination of Large Language Models: A Survey* (2024) – https://arxiv.org/abs/2406.04244
  → static and vendor-reported scores can be contaminated; vendor claims weigh less, fresh benchmarks more.
- Chiang et al., *Chatbot Arena* (2024) – https://arxiv.org/abs/2403.04132 · Boubdir et al., *Elo Uncovered* (2023) – https://arxiv.org/abs/2311.17295 ·
  Singh et al., *The Leaderboard Illusion* (2025) – https://arxiv.org/abs/2504.20879
  → preference rankings are useful but biased and drift; Arena counts as "community", is capped when frozen, and never decides alone.
- Epoch AI, Epoch Capabilities Index – https://epoch.ai/benchmarks/eci
  → a general capability index across benchmarks, used where no use-case benchmark exists.

### Combining many sources fairly
- Perlitz et al., *Do These LLM Benchmarks Agree? Fixing Benchmark Evaluation with BenchBench* (2024) – https://arxiv.org/abs/2407.13696
  → benchmarks disagree; scores are aligned on a common scale before they are combined.
- Polo et al., *tinyBenchmarks: evaluating LLMs with fewer examples* (2024) – https://arxiv.org/abs/2402.14992
  → item-response ideas: abilities can be estimated from partial coverage; missing values are unknown, not bad.
- Leys et al., *Detecting outliers: Do not use standard deviation around the mean, use absolute deviation around the median* (2013) – https://doi.org/10.1016/j.jesp.2013.03.013
  → the consensus check uses median and MAD, so one wrong source cannot shift the reference.
- EvalEval Coalition, *Every Eval Ever: A Unifying Schema and Community Repository for AI Evaluation Results* (2026) – https://arxiv.org/abs/2606.14516
  → the result format of Source Protocol v1, so evaluation results carry their run context and stay comparable.

### Related, deliberately out of scope
- Ong et al., *RouteLLM: Learning to Route LLMs with Preference Data* (2024) – https://arxiv.org/abs/2406.18665
  → per-request routing between models; LocalAI-Wizard chooses which models to install and keep, routing stays with the inference platform.

### Prior art & acknowledgements

LocalAI-Wizard stands on other people's work. What we used or adopted, and what we only looked at:

**Projects and ideas**

- [whichllm](https://github.com/Andyyyy64/whichllm) (MIT) — evidence tiers for benchmark lookups (direct, base model,
  variant, same line) and the lineage lookup through Hugging Face `base_model`; its name table `aa_names.json` is
  bundled with attribution. The built-in source `whichllm` reads its published LiveBench copy, name table and
  llama.cpp speed runs (pinned to a release); its Artificial Analysis-derived values and hand estimates are never used.
- [llmfit](https://github.com/AlexsJones/llmfit) (MIT) — memory fit bands, the KV cache from the architecture, the
  tool-call probe through the real runtime (ideas, no code).
- [llmrank](https://github.com/cholf5/llmrank) (MIT) — data hygiene: a source URL and an update date on every score.
- [localllm-advisor](https://github.com/localllm-advisor/localllm-advisor) (MIT) — the √coverage damping of a score
  whose benchmarks are partly missing.
- [aws-samples/fm-leaderboarder](https://github.com/aws-samples/fm-leaderboarder) (Apache-2.0) — the idea of an own
  per-use-case evaluation; considered, not built (own run statistics and ratings take its place).
- [RouteLLM](https://github.com/lm-sys/RouteLLM), Not Diamond RoRF and
  [vLLM Semantic Router](https://github.com/vllm-project/semantic-router) — per-request routing; related, deliberately
  out of scope (LocalAI-Wizard chooses which models run, not where one request goes).

**Standards**

- [Every Eval Ever](https://github.com/evaleval/every_eval_ever) (EvalEval Coalition, MIT) — the evaluation record
  schema of the Source Protocol's `results` document (bundled in `spec/schemas/eee`).
- Hugging Face model cards and `config.json` — lineage, release dates and the architecture (attention, experts).
- [OpenAPI 3.1](https://spec.openapis.org/oas/v3.1.0) — the service API and the Source Protocol.

**Data sources** — see the table below: Epoch AI Benchmarking Hub and LMArena (CC BY 4.0), BFCL (Apache-2.0), the
Hugging Face Hub API, the LocalAI gallery; Artificial Analysis only if you enable it (its terms). There are no built-in
legal or medical leaderboards.

**Platform** — [LocalAI](https://github.com/mudler/LocalAI) as the inference server; the memory and speed rules follow
how [llama.cpp](https://github.com/ggml-org/llama.cpp) and [vLLM](https://github.com/vllm-project/vllm) load models
(KV cache, sliding window, MoE expert offload).

**Libraries** — ASP.NET Core and .NET 10, [Swashbuckle](https://github.com/domaindrivendev/Swashbuckle.AspNetCore)
Swagger UI, [Serilog](https://serilog.net) (Serilog.AspNetCore),
[Entity Framework Core](https://learn.microsoft.com/ef/core/) with SQLite and [Npgsql](https://www.npgsql.org),
[Microsoft.Extensions.Http.Resilience](https://learn.microsoft.com/dotnet/core/resilience/http-resilience), [ArchUnitNET](https://github.com/TNG/ArchUnitNET), [xUnit v3](https://xunit.net),
[Shouldly](https://github.com/shouldly/shouldly), [NSubstitute](https://nsubstitute.github.io),
[Testcontainers](https://dotnet.testcontainers.org).

## License

Apache License 2.0, see [LICENSE](LICENSE). Copyright 2026 2Solution GmbH; keep the [NOTICE](NOTICE) file in every
copy or derivative work.
