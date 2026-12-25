# 0010 Structured logging

Status: accepted 2026-12-25

## Context

LocalAiPilot runs unattended: background loops refresh sources, run the daily check and drive switches. An operator
needs to see what happened and why, correlate a caller's request with what followed, and ship the log to a store - and
the log must never become a leak of the keys LocalAiPilot holds (the LocalAI key, source keys, the service key) or of
anything a user typed.

Existing software checked: Microsoft.Extensions.Logging (the .NET abstraction every library logs through); Serilog
(structured events, JSON formatters, configuration from appsettings, `UseSerilogRequestLogging`), NLog and
OpenTelemetry logging. Serilog is the most common structured logger for ASP.NET Core and is configured from the same
appsettings/environment layers the service already uses.

## Decision

- **Layers**: the Domain does not log (pure rules; ArchUnitNET rule `DomainDoesNotLog`). Application and
  Infrastructure log through `ILogger<T>` of Microsoft.Extensions.Logging only. Serilog is wired by the Host alone
  (rule `OnlyTheHostKnowsSerilog`).
- **Serilog.AspNetCore**, configured from the `Serilog` section: compact JSON to the console by default
  (`RenderedCompactJsonFormatter`); a rolling file when configured (Serilog.Sinks.File is shipped). Every event carries
  `Application`, `Version`, `Environment`.
- **Correlation**: `X-Correlation-Id` from the caller (letters, digits, `-_.`, at most 64 characters) or a new id; it is
  returned in the response header and attached to every event of the request (`CorrelationId`). Background loops open
  a scope with a `RunId` per round.
- **Request log** (`UseSerilogRequestLogging`): method, path without query string, status, duration; health checks at
  Verbose.
- **Events**: the start-up configuration summary (what is connected and enabled; for keys only whether one is set),
  source refreshes and failures, the refresh guard, LocalAI calls (method, path, status, duration at Debug; failures
  at Warning), proposals, queued switches and every switch round, failover chain repairs, the daily check's findings,
  source validation failures, authentication failures (path, client address, reason - never the header).
- **Never logged**: API keys, tokens, Authorization headers, request bodies, prompts. The HttpClientFactory's own
  logging is removed from the outbound clients because it hands the raw request headers to the logger as structured
  state (a test found the source key in a captured event); objects whose type has a `Key`/`Token` property are not
  destructured.
- A test captures every event through an in-memory Serilog sink (as JSON, with all properties) and asserts that no key
  and no sent token appears.

## Consequences

- Logs are machine-readable and correlatable with the caller (aipc passes its request id as `X-Correlation-Id`).
- Log levels per category are set with environment variables, e.g. `Serilog__MinimumLevel__Default=Debug` or
  `Serilog__MinimumLevel__Override__TwoSolution.LocalAiPilot=Debug`.
- New log statements must not include secrets; the in-memory sink test guards the API paths.
