# Title

LocalAI-Wizard: open-source service that picks the best local LLM for your hardware + use case and explains why (LocalAI)

# Body

I got tired of guessing which GGUF fits my GPU *and* is actually good at what I need, so we built a small self-hosted
service for it (Apache-2.0, .NET 10).

- You choose use cases (coding, legal, research, office, …) — it proposes a main model and a bigger fallback.
- Memory includes the KV cache at the context you actually load (hybrid models like Qwen3.5+/Nemotron-H only count
  attention layers; MoE speed uses the active experts).
- Quality comes from Epoch AI, LMArena and BFCL, put on one scale, plus LocalAI's own gallery tags — every number in a
  proposal has its source, link and date.
- It switches models in LocalAI safely (download → load → switch, rollback on failure).
- You can plug in your own benchmark sources (static JSON files are enough).

We ran it against the leaderboards on 180 hardware/use-case combinations and published the report, including the 10
cases where we still disagree with the leaderboards and why:
https://github.com/2-Solution/localai-wizard/blob/main/docs/evaluation/scenario-report.md

Repo: https://github.com/2-Solution/localai-wizard

Happy to hear where its picks look wrong on your hardware.
