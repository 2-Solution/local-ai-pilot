# Concurrency check: workstation

Profile `workstation`: NVIDIA RTX PRO 6000 Blackwell Max-Q Workstation Edition, 246 GB RAM. Speeds as single / per user / aggregate tok/s, the most parallel requests whose KV cache fits, and the basis ([ADR 0017](../adr/0017-throughput-under-parallel-requests.md)). Rank = place of the best qwen4-35b-a3b entry among the ranked main candidates.

| use cases | concurrency | pick | pick speed | qwen4-35b-a3b rank | its entry | its speed |
|---|---|---|---|---|---|---|
| programming | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | 11 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| programming | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| legal | 1 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 52.2 / 52.2, max 24, single | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| legal | 16 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 47.8 / 764.8, max 24, batched | 4 | qwen4-35b-a3b-iq3-xxs | 192 / 108.2 / 1731.2, max 104, batched |
| medical | 1 | qwen3.5-122b-a10b | 119.8 / 119.8 / 119.8, max 6, single | 11 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| medical | 16 | qwen3.5-122b-a10b | 119.8 / 26.3 / 420.6, max 6, batched | not ranked | – | – |
| research | 1 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 52.2 / 52.2, max 24, single | 5 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| research | 16 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 47.8 / 764.8, max 24, batched | 4 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| data | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | 11 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| data | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| office | 1 | qwen3.5-122b-a10b | 119.8 / 119.8 / 119.8, max 6, single | 6 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| office | 16 | qwen3.5-122b-a10b | 119.8 / 26.3 / 420.6, max 6, batched | 6 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| creative | 1 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 52.2 / 52.2, max 24, single | 6 | qwen4-35b-a3b-iq3-xxs | 192 / 192 / 192, max 104, single |
| creative | 16 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 47.8 / 764.8, max 24, batched | 4 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| support | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| support | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | 6 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| programming + data | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | not ranked | – | – |
| programming + data | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | not ranked | – | – |
| legal + research | 1 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 52.2 / 52.2, max 24, single | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| legal + research | 16 | qwen3.8-27b-jumbo-fusion-q8 | 52.2 / 47.8 / 764.8, max 24, batched | 4 | qwen4-35b-a3b-iq3-xxs | 192 / 108.2 / 1731.2, max 104, batched |
| office + support + creative | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | 9 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| office + support + creative | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | 6 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |
| general | 1 | qwen3.8-27b-q8 | 52.2 / 52.2 / 52.2, max 3, single | 7 | qwen4-35b-a3b-iq4-xs | 185.8 / 185.8 / 185.8, max 98, single |
| general | 16 | qwen3.8-27b-q8 | 52.2 / 9.7 / 154.5, max 3, batched | 5 | qwen4-35b-a3b-iq4-xs | 185.8 / 98.5 / 1576, max 98, batched |

**Reading (25.12.2026, no tuning).**
- The pick is the same at concurrency 1 and 16 in every use-case set. Under 16 requests the dense qwen3.8-27b-q8 keeps
  9.7 tok/s per user. Its 262k-context KV cache leaves room for only 3 sequences at once, so the rest wait. That is
  still above `SoftSpeedTokPerSec` 8, so its speed costs no points, and its quality lead holds.
- qwen4-35b-a3b batches far better: 98.5 tok/s per user, about 1,580 tok/s together, room for 98 sequences. Its rank
  rises at 16 in most sets (programming 11 → 9, legal 9 → 4, general 7 → 5), but its benchmark values stay below the
  picks'.
- To prefer it under load, raise `SoftSpeedTokPerSec` or `MinTokPerSec` for that deployment. The defaults do not
  change for it.
