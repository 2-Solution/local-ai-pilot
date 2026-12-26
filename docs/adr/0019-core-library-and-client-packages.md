# 0019 - Core library and typed client as NuGet packages

Status: accepted 2026-12-26

## Context

LocalAiPilot recommends a local model per use case and machine, explains why and switches it safely. So far the only
way another application could use it was the running service (REST API) or the container image. The layers below the
Host - Abstractions (contracts, ports), Domain (pure rules), Application (use cases) and Infrastructure (adapters) -
are already framework-free enough to be reused, but nothing was packaged: a consumer had to clone the repo, reference
the projects and re-create the composition (options, outbound clients with resilience handlers, adapters behind
ports, use cases, background loops) that today lives in the Host's `Startup.ConfigureServices`.

The question was how a second application embeds the recommendation engine (in-process) or talks to a running
service (typed client), without forking the code.

### Existing software

- **Microsoft.Extensions.AI / Semantic Kernel**: the composition-root pattern - a host registers services via an
  `AddXxx(IServiceCollection, IConfiguration)` extension and owns the pipeline - is the shape this repo already uses
  for its own infrastructure; no LLM recommendation engine exists there to reuse.
- **whichllm / llmfit** (similar recommenders): ship neither a library nor a typed client - only CLIs and web pages.
- **Refit / RichardSzalay McMock**: code generators for HTTP clients; rejected because the API surface is small and
  stable, and a hand-written client keeps the package free of generator dependencies and analyzable by consumers.

## Decision

1. **Two packages, both packed from the repo:**
   - `TwoSolution.LocalAiPilot` (core library): references Abstractions, Domain, Application and Infrastructure and
     exposes the whole composition as `services.AddLocalAiPilot(IConfiguration)`. The Host's `Startup` now calls it,
     so the library and the service share one composition - there is no second copy to keep in sync. Options binding
     (`OptionsSetup`), outbound HTTP with resilience handlers (`Outbound`), adapters behind ports, the use cases, the
     `SwitchSignal`, the `SwitchLoop`/`RefreshLoop` background services and the overlay configuration
     (`OverlayConfiguration.AddOverlay`) live here.
   - `TwoSolution.LocalAiPilot.Client` (typed client): a hand-written `LocalAiPilotClient` over `HttpClient` that
     speaks the service's REST API. It references **only Abstractions** - the contract records are the wire format
     (snake_case JSON) - so a consumer gets typed requests/answers without pulling in the engine.
2. **The client throws a typed error.** Every non-success answer - including the service's Problem Details bodies and
   the Bearer 401 - becomes a `LocalAiPilotApiException` carrying the HTTP status, the stable `error` code (e.g.
   `placement_invalid`, `proposal_changed`, `localai_not_connected`) and the `message`. Callers switch on `Error`,
   never on status strings.
3. **Packaging metadata**: PackageId/Description/Tags/README, Authors and Company `2Solution GmbH`, license
   Apache-2.0, deterministic build, `ContinuousIntegrationBuild` on CI, SourceLink (symbols as `.snupkg`,
   repository `https://github.com/2-Solution/local-ai-pilot`). `Microsoft.SourceLink.GitHub` is on 10.0.116 because
   8.0.0/10.0.100 pull a vulnerable `Microsoft.Build.Tasks.Git` (GHSA-23fw-v26w-5fgq) and the repo builds with
   warnings-as-errors.
4. **Architecture**: an ArchUnitNET rule keeps both packages free of any reference to the Host - the library
   composes, the Host consumes.
5. **Release**: CI (`ci.yml`) packs both projects on `v*` tags; the push to nuget.org runs only when the
   `NUGET_API_KEY` repository secret exists (guard `secrets.NUGET_API_KEY != ''`), so a fork or a secret-less run
   still builds the packages without publishing them.

## Consequences

- A second application embeds the engine with `AddLocalAiPilot` + the use cases it needs, or talks to a running
  service with the typed client; both paths are covered by tests over the real Startup.
- The Host shrinks to the HTTP pipeline (Bearer check, endpoints, OpenAPI, health, Swagger); behaviour changes go
  through the library, so service and library cannot drift apart.
- The client mirrors the API by hand: a new endpoint needs a method here (and a test in `ClientTests`). The wire
  format itself (contracts in Abstractions) is shared, so contract changes reach both sides at compile time.
- Packages are not published yet: the first `v*` tag with the `NUGET_API_KEY` secret set publishes 0.x.0 to nuget.org.