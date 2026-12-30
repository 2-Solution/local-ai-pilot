# Show and tell: LocalAI-Wizard – picks the best model from the LocalAI gallery for your hardware and use case

Hi all,

we built **LocalAI-Wizard** (Apache-2.0, .NET 10, self-hosted): a small service next to LocalAI that answers "which model
from the gallery should I run on *this* machine for *this* job?" — and switches to it safely.

What it does:

- reads the LocalAI gallery (`/models/available`) and what is installed (`/v1/models`),
- checks memory (weights + KV cache, hybrid and MoE models handled) and expected speed on your GPU/RAM,
- weighs independent leaderboards (Epoch AI, LMArena, BFCL) **and the gallery's own tags** (if only LocalAI knows a
  model is good at coding, that counts — with low confidence and clearly labelled),
- proposes a main model and a larger fallback, every value with source, link and date,
- switches through `/models/apply` + `/models/jobs`: download first, then load, then switch, rollback on failure,
- an HTTP API with Swagger UI, plus a findings endpoint for a daily "is there something better?" check.

We tested it against the leaderboards on 180 scenarios (CPU 16 GB up to 96 GB GPUs, unified memory) and documented
every remaining disagreement: <https://github.com/2-Solution/localai-wizard/blob/main/docs/evaluation/scenario-report.md>

Repo: <https://github.com/2-Solution/localai-wizard> — not affiliated with the LocalAI project, just built on it.
Feedback on the gallery integration is very welcome, especially on tags we could read better.
