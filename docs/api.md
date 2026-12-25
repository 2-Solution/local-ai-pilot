# LocalAiPilot HTTP API (v1)

All JSON is `snake_case`. Every route is served under `/api/v1/...` and, unchanged, under `/api/...` (alias of v1).
Every route under `/api/` needs `Authorization: Bearer <key>` (option `Api:Key`, env
`Api__Key` or `LOCAL_AI_PILOT_API_KEY`). `/health` is open and carries no secrets. Errors are
`{"error": "<code>", "message": "<text>"}`.

| Method | Path | What |
|---|---|---|
| GET | `/health` | liveness + LocalAI catalog status + snapshot date |
| GET | `/api/status` | same as `/health`, plus the state summary |
| GET | `/api/usecases` | the use-case catalog `[{id, abilities, privacy}]` |
| GET | `/api/state` | `{selected, applied, pending, previous, history, ratings, imported}` |
| PUT | `/api/selection` | body `{selected: [ids]}` -> `{selected}` (unknown ids dropped) |
| GET | `/api/proposal` | the full proposal (below) |
| POST | `/api/apply` | body `{main, fallback, who}` -> `202 {pending}`; queues downloads, the switch runs in the background |
| POST | `/api/revert` | body `{who}` -> `202 {pending}`; `404 no_previous` |
| POST | `/api/cancel` | body `{who}` -> `{ok: true, cancelled}`; `404 nothing_waits` |
| POST | `/api/ratings` | body `{model?, role, verdict, comment?, who}` -> `{rating}`; `400` on a bad role/verdict/name; empty model = the active model of that role |
| DELETE | `/api/ratings/{id}` | -> `{ok: true}`; `404 unknown` |
| GET | `/api/benchmarks` | the snapshot: `{date, scale_version, sources: [...], unmapped: [...], rows}` |
| POST | `/api/benchmarks/refresh` | refresh now (weekly otherwise) -> same shape plus `{refused: [...]}` |
| POST | `/api/import` | one-time migration: body = an old `usecases.json` (`selected, applied, pending, previous, history, ratings`) -> `{imported: true}`; `409 already_imported` |
| GET | `/api/v1/findings` | the things that need action (below), from the last evaluation |
| POST | `/api/v1/check` | evaluate now (proposal, probes, snapshot, switch state) -> `{checked, findings: [...]}` |
| POST | `/api/v1/probe` | body `{model}` -> `{model, result: ok|flaky|broken, ok, total, ts}` - tool-call probe of an installed model |
| POST | `/api/switch/round` | run one switch round now (the service runs them itself every 30 s while a switch waits, every 5 min otherwise) -> `{note}` |

`apply`, `revert` and `switch/round` answer `503 localai_not_connected` when the LocalAI catalog is disabled or
unreachable; `apply` answers `400 unknown_model` / `400 model_name_invalid`.

## `/health`

```json
{"status": "ok", "version": "0.1.0",
 "catalog": {"source": "localai-gallery", "enabled": true, "connected": true, "count": 812,
             "refreshed": "2026-12-25T10:00:00Z", "error": null},
 "snapshot": {"date": "2026-12-25", "scale_version": "s1:2026-12-25:eci", "rows": 1432}}
```

`catalog.connected = false` with `error: "LocalAI gallery not connected"` when LocalAI is off or unreachable; the
proposal then uses the installed / known models only and carries the note `gallery_unavailable`.

## `/api/proposal`

```json
{
  "usecases": ["programming"], "usecase_key": "programming",
  "active": {"main": "qwen4-35b-a3b-fp8", "fallback": "hy3"},
  "hardware": {"gpus": 1, "vram_gb": 96.0, "vram_other_gb": 2.2, "ram_gb": 246, "ram_other_gb": 64.0,
               "ram_use_gb": 132.8, "headroom": 0.8, "vram_held_gb": 52.8, "gpu_bw_gbs": 1792, "ram_bw_gbs": 200,
               "gpu_free_gb": 79.4},
  "plan": {
    "main": Candidate, "fallback": Candidate|null,
    "notes": ["keep_active", "download_needed", "fallback_download_needed", "no_fallback", "no_candidate",
              "gallery_unavailable", "no_parallel", "switch_pauses_local", "no_benchmark_data", "estimate_only_kept"],
    "fallback_budget_gb": 160.9,
    "memory": [{"memory": "gpu"|"ram", "capacity_gb", "usable_gb", "main_gb", "fallback_gb", "other_gb", "free_gb"}]
  },
  "compare": {"main": {"from", "to", "same", "reasons": [Coded], "tradeoffs": [Coded]}, "fallback": {...}, "optimal": false},
  "state": {"selected", "applied", "pending", "previous", "history", "ratings", "imported"},
  "catalog": {"source", "enabled", "connected", "count", "refreshed", "error"},
  "snapshot": {"date", "scale_version", "sources": [Source]}
}
```

`Coded` = `{"code": "larger", "from_b": 8, "to_b": 32}` - a code plus its numbers; the caller words it. Reason codes:
`clear_gain, nothing_active, covers_outage, better_for_usecase, quality_tier, larger, newer, fits_gpu, faster,
proposal_rank, better_benchmark`; trade-off codes: `loses_abilities, quality_tier_lower, smaller, uses_ram,
more_memory, slower, download`.

`Candidate`:

```json
{"name": "qwen4-35b-a3b-fp8", "gallery": "qwen4-35b-a3b", "params_b": 35, "active_b": 3.0, "size_gb": 23.1,
 "placement": {"gpu_gb": 23.1, "ram_gb": 0.0}, "installed": true, "abilities": ["code", "tools"], "fit": 1.0,
 "fit_assumed": false, "tier": "ability", "quality": 71.4, "margin": 12.3, "context": 131072,
 "fit_band": "roomy|good|tight", "tok_s": 84.2, "speed_confidence": "measured_local|calibrated|estimated",
 "tool_probe": "ok|flaky|broken|null", "confidence": "high|medium|low|estimate",
 "status": {"state": "active|proposed|downloading|unloading|loading|switching|failed", "progress": 42},
 "signals": [Signal], "deciding": "benchmark|run_stats|rating|heuristic"}
```

`Signal` - one per value the quality rests on; every external value has `url`, `date`, `scale_version`, `tier`:

```json
{"kind": "benchmark", "source": "epoch", "source_name": "Epoch AI", "benchmark": "swe_bench_verified",
 "model": "Qwen4-35B-A3B", "raw": 0.61, "value": 64.2, "url": "https://epoch.ai/benchmarks/swe-bench-verified",
 "date": "2026-12-21", "scale_version": "s1:2026-12-25:eci", "tier": "direct|base_model|variant|line|vendor",
 "weight": 1.0, "license": "CC-BY-4.0", "deciding": true}
```

Own values have no `url`: `{"kind": "run_stats", "runs": 42, "success": 0.93, "value": 0}`,
`{"kind": "tool_probe", "result": "flaky"}`, `{"kind": "rating", "verdict": "good"}`,
`{"kind": "heuristic", "value": 54.0, "label": "estimate"}`, `{"kind": "speed", "tok_s": 84.2, "confidence": "calibrated"}`.

`Source` = `{"id", "name", "url", "license", "as_of", "frozen", "rows", "scale": {"mean", "sd", "overlap"}}`.

`pending` = `{"main", "fallback", "who", "ts", "jobs": {name: uuid}, "state", "progress": {name: pct},
"download": {name: {"done_gb", "total_gb", "rate_mbs", "eta_s"}}, "error", "tries", "revert", "old_main",
"old_fallback", "main_gpu_gb", "fb_gpu_gb", "fallback_ram_gb", "pauses", "expected_load_s", "phase_ts": {phase: iso}}`.

`applied` = `{"main", "fallback", "who", "ts", "queued", "host_out", "paused", "revert"}`; `previous` / `history[]` =
`{"main", "fallback", "ts"}`; `ratings[]` = `{"id", "model", "role", "verdict", "usecases", "comment", "reason", "who", "ts"}`.

## Findings

`GET /api/v1/findings` -> `{checked: "2026-12-25T10:00:00Z", findings: [Finding]}`:

```json
{"id": "f-better_proposal-1a2b3c4d", "fingerprint": "1a2b3c4d5e6f7a8b",
 "kind": "better_proposal", "severity": "info|warning|critical",
 "title": "A clearly better main model is available",
 "explanation": "glm-5-air scores 72.4 against 58.1 (+14.3, margin 10) for programming.",
 "signals": [Signal], "usecases": ["programming"], "models": ["glm-5-air", "qwen4-35b-a3b-fp8"],
 "action": {"kind": "apply-proposal", "proposal_id": "p-9f8e7d6c", "main": "glm-5-air", "fallback": "hy3"},
 "params": {"margin": 14.3, "min": 10}}
```

The `fingerprint` is a stable hash of kind + use-case key + the models/values that define the situation (not of
times or scores), so the same situation keeps the same id and callers can dedupe; a changed situation gets a new id.
Kinds and actions:

| kind | severity | action |
|---|---|---|
| `better_proposal` (keep-or-switch says switch, margin >= SWITCH_MARGIN) | info | `apply-proposal` |
| `fallback_missing` (no fallback while a main model runs) | warning | `apply-proposal` when a fallback is proposed, else `none` |
| `fallback_dominated` (the running fallback is no stronger than the main model, or beaten on quality, speed and memory) | warning | `apply-proposal` |
| `tool_probe_broken` (current main/fallback) | critical (fallback) / warning (main) | `apply-proposal` or `probe` |
| `switch_failed` / `switch_stuck` (a waiting switch failed, or sits in one phase > 2 h) | critical / warning | `cancel-switch` |
| `poor_run_stats` (active model: upper CI bound of the success rate < 0.8 over >= 20 runs) | warning | `apply-proposal` or `none` |
| `bad_rating` (active model rated "not good" for these use cases) | warning | `apply-proposal` |
| `snapshot_stale` (older than 14 days) / `refresh_refused` (the refresh guard kept rows) | info / warning | `refresh-benchmarks` |
| `gallery_not_connected` (LocalAI catalog off or unreachable) | warning | `none` |

`proposal_id` = a stable hash of use-case key + main + fallback; `POST /api/v1/apply` accepts `{proposal_id, who}`
instead of `{main, fallback}` and answers `409 proposal_changed` when the current proposal has another id.

## Host actions (the port `IHostActions`, called by LocalAiPilot)

The privileged steps run in the host application, never in LocalAiPilot. Option `HostActions:BaseUrl` (e.g.
`http://aipc-center:8000/api/internal/local-ai-pilot`), same Bearer key. Off when the URL is empty: the proposal
then uses the machine figures it can read itself (none: CPU only, no RAM figure) and `apply` answers
`503 host_actions_not_configured`.

| Method | Path | Body / answer |
|---|---|---|
| GET | `/machine` | `{gpus: [{index, name, mem_total_mb, mem_used_mb, bandwidth_gbs?}], ram_gb, ram_used_gb, ram_bw_gbs?}` |
| GET | `/active` | `{main, fallback}` - what the platform uses now |
| GET | `/runstats` | `{models: {name: {runs, success, success_low, success_high, tok_s?}}}` |
| POST | `/default` | `{model}` -> `{output}` - make `model` the platform's default (main) model |
| POST | `/fallback` | `{model}` -> `{output}` - persist the fallback model (the chain itself is posted by LocalAiPilot through LocalAI's API) |
| POST | `/placement` | `{model, ram_gb}` -> `{ok}` - place the fallback in GPU and RAM |

## LocalAI calls (the port `ICatalogSource` / `ILocalAi`, option section `LocalAi`)

`GET /models/available` (gallery), `GET /v1/models` (installed), `GET /api/models/config-json/<name>` (config, chain),
`GET /api/settings` (`single_backend`, `max_active_backends`), `POST /models/apply {id}` -> `{uuid}`,
`GET /models/jobs/<uuid>`, `POST /api/operations/<uuid>/cancel`, `POST /backend/shutdown {model}`,
`POST /backend/load {model}`, `POST /v1/chat/completions` (warm-up, tool-call probe),
`POST /models/edit/<chain>` (the routed chain from the template file `Chain:TemplateFile`, `@FALLBACK_MODEL@` filled in).
