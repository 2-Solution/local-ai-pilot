# 0003 Source Protocol v1, kinds, Every Eval Ever, configurable built-ins

Status: accepted 2026-12-25

## Context

The operator wants users to plug in additional sources, the known sources preconfigured in appsettings and changeable,
every built-in source switchable and its host adjustable (mirror, proxy), and different kinds of sources kept apart.
Hard-coded adapters per leaderboard would make every new source a code change.

Existing software checked: **Every Eval Ever** (evaleval/every_eval_ever, MIT) defines a JSON Schema for evaluation
records, already used by several evaluation datasets (e.g. the EEE datastore on Hugging Face); adopting it lets those
datasets plug in without code. HELM and the Open LLM Leaderboard publish their own formats without a schema for third
parties. For catalogs, metadata, name mappings and capabilities no common format exists.

## Decision

- **Source Protocol v1**: a source answers `GET {base}manifest` (protocol `localaipilot-source/1`, id, name, kinds,
  origin, license, attribution, optional updated/frozen) and one document per kind it lists: `results` (benchmark, an
  array of Every Eval Ever 0.3.0 records), `models` (catalog), `models/{id}` (metadata), `mappings`, `measurements`,
  `capabilities` (ADR 0004). A static source may serve the same documents with `.json`. Schemas in `spec/schemas`,
  OpenAPI in `spec/source-protocol.openapi.yaml`, both served under `/spec`.
- The **kind** says only what is delivered; trust comes from the **origin** (independent, community, vendor, curated,
  own) and an optional per-source weight (ADR 0005). Use-case relevance is never set by a source: benchmark ids come
  from `evaluation_name` and LocalAiPilot's own table maps them to use cases.
- The **built-ins are connectors** that implement the same protocol (served under `/sources/{id}/...`): localai-gallery,
  epoch, lmarena, bfcl, huggingface, whichllm-tables, whichllm (its LiveBench copy, name table and llama.cpp speed runs,
  pinned to a release; never its Artificial Analysis-derived values or hand estimates), overrides, artificial-analysis (off: its terms forbid
  model-selection guidance for third parties; it needs a key).
- **Configuration** is the dictionary `Sources` keyed by id: every built-in listed in appsettings with `Enabled`;
  `Url: null` = default host; a `Url` replaces the host and keeps the connector's paths; named `Endpoints` for
  connectors with several hosts; `localai-gallery` reads the inference system unless it has a `Url`; any other id is an
  external protocol source and must have a `Url`. Overlay folder and environment variables override; changes apply
  without restart; an invalid change keeps the last valid set and shows the error.
- **Safety**: https only (plain http only for hosts in `SourceSettings:AllowHttp`), redirects only to the same host,
  time and size limits, a source key only as Bearer (never logged or returned), every record checked against its schema
  (invalid ones dropped and counted), each source isolated (its failure is shown, the others continue, the last good
  data stays; a refresh that loses more than 30 % of the rows is refused).
- `POST /api/v1/sources/validate` checks a URL; `GET /api/v1/sources` lists every source with enabled state, effective
  host, default or overridden, last refresh, rows, dropped records and errors.

## Consequences

- Legal and medical leaderboards have no usable built-in source; they come as external sources (README "Write your own
  source"). An editor for sources in the aipc UI is a later item (aipc #399).
- `/sources/*` requires the Bearer key like `/api` (the built-ins may serve data whose terms allow no republication).
- The section for the shared limits is `SourceSettings` (not `Sources:...`), because `Sources` is the dictionary.

## References

- The result format of the protocol: EvalEval Coalition, *Every Eval Ever* (2026), https://arxiv.org/abs/2606.14516.
