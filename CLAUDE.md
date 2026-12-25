# LocalAiPilot - rules for agents

LocalAiPilot is a project by 2Solution GmbH: it recommends local AI models per use case and machine, explains why,
and switches them safely. Read `README.md` and `docs/adr/` before changing behaviour.

## Working rules

- **Project language English**: code, identifiers, comments, docs, commit messages. Talk to the user in their language.
- **Worktrees**: never work in the main checkout `~/github/local-ai-pilot`. Every agent and session works in its own
  plain git worktree inside the repo's `.git` folder:
  `git -C ~/github/local-ai-pilot worktree add .git/wt/<name> -b <branch> origin/<base>`.
  No Claude Code worktree isolation, no second clone.
- **LTS only**: .NET, base images and packages on the current LTS (today .NET 10).
- **Secrets**: API keys (LocalAI, Artificial Analysis, the service's own key) come from configuration or secret files
  only; they are never logged and never returned by the API.
- **Every decision gets an ADR in the same change**: `docs/adr/NNNN-title.md` (Status · Context incl. "Existing
  software" research · Decision · Consequences) plus a line in `docs/adr/0000-index.md`.
- **No own UI.** A UI built on LocalAiPilot follows the style guide of its product; inside the 2Solution AI Platform
  Center that is aipc's `docs/STYLE-GUIDE.md` (aipc ADR 0034). If LocalAiPilot ever gets its own UI, it must ship
  `docs/STYLE-GUIDE.md` first.
- Builds, images and releases run through the CI workflow (`.github/workflows/ci.yml`); locally `dotnet build` and
  `dotnet test` are fine.

## Stack and test standards

These apply to this repo and to every new 2Solution project unless a decision record says otherwise.

- **Language**: C# on the current .NET LTS. Another language or library only when it is clearly better - ask first.
- **UI**: Blazor wherever a UI is useful.
- **Database access**: Entity Framework Core.
- **Host**: a real `Startup.cs` with `ConfigureServices` and `Configure` (Program.cs only builds the host).
- **Architecture**: five layers - Abstractions (contracts, ports, protocol documents), Domain (pure rules, no
  framework), Application (use cases over ports), Infrastructure (adapters: HTTP, files, sources), Host
  (composition, endpoints, options). Rules in `docs/adr/0001-architecture.md`.
- **Architecture tests**: ArchUnitNET (`TngTech.ArchUnitNET.xUnitV3`) in `tests/*.ArchitectureTests`; every rule is
  shown to fail on a deliberate violation once (and the test `AViolationIsDetected` keeps proving the checker finds
  violations).
- **Unit tests**: xUnit v3 on Microsoft.Testing.Platform, Shouldly for assertions, NSubstitute for test doubles.
- **API tests**: Microsoft.AspNetCore.Mvc.Testing (`WebApplicationFactory`) over the real Startup.
- **UI component tests**: bUnit. **Database tests**: Testcontainers. **End-to-end browser tests**: Playwright.
- `dotnet test` (solution-wide, `global.json` selects Microsoft.Testing.Platform) runs every test; CI runs the same.
