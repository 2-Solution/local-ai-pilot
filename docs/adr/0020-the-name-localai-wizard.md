# 0020 The name LocalAI-Wizard

Status: accepted 2026-12-28; replaces the name in [0008](0008-license-and-name.md) (licence and NOTICE stay)

## Context

LocalAiPilot gets a new name that says what it does: it leads through the choice of a local model for LocalAI.

Checked on 28.12.2026: no repository on GitHub, package on nuget.org, PyPI or npm and no image on Docker Hub is called
"LocalAI-Wizard" or "LocalAiWizard". Nothing was ever published on nuget.org under the old name.

LocalAI is another project's name. Its rules are in
[BRAND-USAGE.md](https://github.com/mudler/LocalAI/blob/master/BRAND-USAGE.md): the name, the logo and the mascot are not
covered by LocalAI's MIT licence, they may not suggest that LocalAI made or approved a product, they are not to be used in
the name or package name of another project, and anything beyond the page needs the maintainers' agreement.

## Decision

- Display name **LocalAI-Wizard**; namespaces, assemblies and packages `TwoSolution.LocalAiWizard` and
  `TwoSolution.LocalAiWizard.Client`; image `ghcr.io/2-solution/localai-wizard`; repository `2-Solution/localai-wizard`.
- README, NOTICE, the package descriptions, the image label and the API description say "Works with LocalAI; not
  affiliated with the LocalAI project." The icon is our own; LocalAI's logo is no part of it.
- **The LocalAI maintainers are asked before the first release under this name** (see the rules above).
- Version 0.3.0: package, namespace and image names change; the API does not.
- Existing installations keep running, and nothing is moved:

| Old | Now |
|---|---|
| `LOCAL_AI_PILOT_API_KEY` | read when neither `Api:Key` nor `LOCALAI_WIZARD_API_KEY` is set; a warning in the log |
| `local-ai-pilot.db` | used as long as there is no `localai-wizard.db`; a line in the log |
| `TwoSolution.LocalAiPilot.Host.dll` | a link in the image, for health checks in existing compose files |
| `localaipilot-source/1`, the `$id`s of the schemas | unchanged: sources and validators outside this repository name them |

## Consequences

- Log filters on `Application` and log levels per category (`TwoSolution.LocalAiPilot`) must be changed by hand.
- Records up to 0019 and the environment variables of the test harness (`LAP_*`) keep the old name.
