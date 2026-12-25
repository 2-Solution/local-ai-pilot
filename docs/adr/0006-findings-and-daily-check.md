# 0006 Findings API and the caller's daily check

Status: accepted 2026-12-25

## Context

The operator wants aipc to ask once a day whether something better exists and to turn the answer into a suggested
action; the use-case selector's "action needed" is bound to those suggested actions. LocalAiPilot must therefore say
what needs action in a form a caller can deduplicate and act on.

Existing software checked: the advisors of ADR 0002 print a ranking; none reports changes over time or offers
actions.

## Decision

- `GET /api/v1/findings` (the last result) and `POST /api/v1/check` (evaluate now; also run daily by the service).
- A finding: id, **fingerprint** (FNV-1a over kind, use-case set, models and the facts that define the situation, never
  times or scores), kind, severity (info/warning/critical), title, explanation, signals, use cases, models, action and
  params. Kinds: better_proposal, fallback_missing, fallback_dominated, tool_probe_broken, poor_run_stats, bad_rating,
  switch_failed, switch_stuck, refresh_refused, snapshot_stale, gallery_not_connected.
- Actions: `apply-proposal` (with `proposal_id`, main, fallback; `POST /api/v1/apply` with that id answers 409
  `proposal_changed` if the proposal moved on), `cancel-switch`, `refresh-benchmarks`, `probe`, `none`.
- LocalAiPilot never switches on its own; the caller decides (aipc shows switches as suggestions with auto off).

## Consequences

- A caller stores the fingerprint with its suggestion and creates a new one only when the fingerprint changes.
