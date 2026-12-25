# 0014 Health checks, resilience and Problem Details

Status: accepted 2026-12-25

## Context

LocalAiPilot runs as a container next to LocalAI and is called by other services (the AI Platform Center). An
orchestrator needs to know whether the process lives, whether start-up (database migration) finished and whether it
can serve; callers need errors in a form they can handle generically; and every outbound call (LocalAI, public
leaderboards, the caller's host actions) crosses a network that sometimes fails.

Existing software checked: ASP.NET Core health checks (`Microsoft.Extensions.Diagnostics.HealthChecks`,
`HealthCheckService`), AspNetCore.Diagnostics.HealthChecks (community checks and UI; not needed for three own
checks), Polly directly vs. Microsoft.Extensions.Http.Resilience (Polly v8 pipelines with tested defaults for
HttpClientFactory), ASP.NET Core `AddProblemDetails` / `IProblemDetailsService` for RFC 9457.

## Decision

- **Health**: three endpoints, unauthenticated, documented in Swagger, answering
  `{status, duration_ms, checks: [{name, status, duration_ms, description}]}`:
  - `/health/live`: no checks; the process answers. The image's `HEALTHCHECK` (`--probe`) calls it.
  - `/health/startup`: the `database` check (reachable and migrated).
  - `/health/ready`: `database` (Unhealthy when down → 503), `localai` (Degraded when unreachable: state, sources and
    findings still work; Healthy with a note when no inference system is configured), `data` (Degraded before the
    first snapshot or with no source enabled). Degraded answers 200, so a slow LocalAI does not take the service out
    of rotation.
  - `/health` stays as before (version, catalog and snapshot status) for existing callers.
  - Check descriptions name the provider and the exception type only, never a connection string, host or key.
  - The database is migrated by a hosted service at start; a failure is logged and retried on first use.
- **Resilience**: one named HttpClient per target (LocalAi, Sources, HostActions) with the standard resilience handler
  (retry with exponential backoff and jitter, circuit breaker, attempt and total timeouts). Retries only for safe
  methods: an install, a switch or a host action is never repeated. Defaults per client, overridable through
  `Resilience:{Client}`; `Resilience:Enabled=false` switches the handlers off. The factory's own logging is removed
  because it hands request headers (Authorization) to the logger as structured state (ADR 0010).
- **Problem Details** (RFC 9457) for every error: use case outcomes, the 401 of the key check, 404/405 of the routing
  (status code pages) and unhandled exceptions (exception handler). Extensions: `error` (the stable code clients
  switch on), `message` (the text, as the first version answered) and `correlation_id` (the request's
  X-Correlation-Id, ADR 0010). A 500 never shows the exception message or stack; the log keeps them with the
  correlation id.

## Consequences

- Probes are cheap (`/health/live` touches nothing); readiness costs one database round trip, one LocalAI request
  (5 s cap) and a snapshot date lookup.
- Clients that read `error`/`message` keep working; new clients can use the standard Problem Details fields.
- Tests: health endpoints with a working and a broken database (no connection detail in the answer or the log),
  Problem Details shape for 401, 404, 503 and an unhandled exception, and the existing no-secret-in-log tests over the
  resilience pipeline.
