# Comparison with other tools (public subset)

Recorded: 2026-12-25T16:57:01Z · whichllm 0.6.11 · llmfit 1.1.27 · 15 machine profiles × general/coding.

Reference: the mean leaderboard percentile of a tool's top pick among every model that fits the machine by the reference's rule (weights × 1.15 within 90 % of the GPU plus 75 % of the RAM, ≥ 5 tok/s from the bandwidth), over the LocalAI catalog plus every model any tool proposed. Top 3 = at least the third-best reference value of that pool.

This page lists only the scenarios where LocalAI-Wizard's pick is at least as good as every other tool's by the reference (and fits); the full comparison is kept privately for improving LocalAI-Wizard.

| scenario | LocalAI-Wizard | whichllm | llmfit |
|---|---|---|---|
| cpu-32 / general | qwen4-35b-a3b-iq4-xs · ref 69, #1/18 · top 3 | Qwen/Qwen4-35B-A3B · ref 69 | kshitijthakkar/deepseek-v4-mini-1B-from-flash · no leaderboard value |
| gpu-24 / general | qwen3.8-27b-q4-mtp · ref 81, #1/31 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #5/31 | sahilchachra/Qwythos-9B-Claude-Mythos-5-1M-NVFP4 · no leaderboard value |
| gpu-24 / coding | qwen3.8-27b-q4-mtp · ref 85, #1/26 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| gpu-32 / general | qwen3.8-27b-q4-mtp · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | sahilchachra/Qwythos-9B-Claude-Mythos-5-1M-NVFP4 · no leaderboard value |
| gpu-32 / coding | qwen3.8-27b-q4-mtp · ref 85, #1/29 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| gpu-2x24 / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | sahilchachra/Qwythos-9B-Claude-Mythos-5-1M-NVFP4 · no leaderboard value |
| gpu-2x24 / coding | qwen3.8-27b-q8 · ref 85, #1/28 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| gpu-48 / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | sahilchachra/Qwythos-9B-Claude-Mythos-5-1M-NVFP4 · no leaderboard value |
| gpu-48 / coding | qwen3.8-27b-q8 · ref 85, #1/29 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| gpu-80 / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | AxonZeta/Qwen3.8-Flash-Next-AZ-Focus-INT4 · no leaderboard value |
| gpu-80 / coding | qwen3.8-27b-q8 · ref 85, #1/30 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| gpu-96 / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | AxonZeta/Qwen3.8-Flash-Next-AZ-Focus-INT4 · no leaderboard value |
| gpu-96 / coding | qwen3.8-27b-q8 · ref 85, #1/30 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| workstation / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #6/34 | AxonZeta/Qwen3.8-Flash-Next-AZ-Focus-INT4 · no leaderboard value |
| workstation / coding | qwen3.8-27b-q8 · ref 85, #1/30 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | Sharunkrish/WhiteRabbitNeo-2.5-Qwen-2.5-Coder-7B-AWQ · no leaderboard value |
| unified-64 / general | qwen3.8-27b-q8 · ref 81, #1/31 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #5/31 | MethodWhite/qwen35-9b-hsaq-gptq · no leaderboard value |
| unified-64 / coding | qwen3.8-27b-q8 · ref 85, #1/25 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | pragmaticcs/Triumvirate-Qwopus-MiMo-Ornith-9B-Coder-W4A16-AWQ · no leaderboard value |
| unified-128 / general | qwen3.8-27b-q8 · ref 81, #1/34 · top 3 | Qwen/Qwen4-35B-A3B · ref 69, #7/34 | Digisensus/Qwen3.8-27B-Digisensus-NVFP4-RTX5090-256K · no leaderboard value |
| unified-128 / coding | qwen3.8-27b-q8 · ref 85, #1/28 · top 3 | Qwen/Qwen4-35B-A3B · no leaderboard value | shuftie/Swift-1.5-Qwen3.8-27B-OpenCode-W4A16-AutoRound · no leaderboard value |
