# 0018 Ranked proposals: a count parameter, always-on speed/quality options, fallback quality rule

Status: accepted 2026-12-26 (operator decisions of 26.12.2026)

## Context

The use-cases page of the AI Platform Center could not offer a real choice: LocalAiPilot returned variants only on a
close call (ADR 0016), and on the operator's machine the decision was not close (`close_call` false, empty variants),
so the page showed a single option. The operator asked for at least two options per proposal - one toward quality, one
toward speed - shown graphically, with the caller (aipc) asking for a fixed number of ranked proposals and deciding
itself whether a low-ranked one is still worth showing. The operator also required that a fallback model only be
proposed when it beats the main model on quality: "if the fallback does not beat the main model in quality it should
not be proposed; instead one that is better should be looked for, even if that becomes very slow through the
resources."

Existing software checked: llama.cpp, LocalAI and whichllm rank models but return a single recommendation - no
ranked alternative list. OpenRouter and model-router style services return a *ranked* list of alternatives per
request (rank + relative score gap), which is the pattern adopted here: the caller asks for N and filters the tail
itself. The trade-off machinery of ADR 0016 (coded trade-offs, quality without the soft speed factor) is reused.

## Decision

1. **Proposal count parameter.** `GET /api/v1/proposal?proposals=1..10` (code `proposals_invalid` outside that
   range; request-level like `concurrency`, no configuration default). From 2 on, `plan.variants` always carries the
   ranked options of the main model - close call or not - capped by `MaxVariants` and the requested count:
   - the recommendation (the proposed main), marked `recommended`, `rank` 1, `gap` 0;
   - at least one **speed-oriented** option: the fastest candidate whose quality (score without the soft speed factor)
     does not lose more than `CloseCallQualityGap` (default 10) against the recommendation, labelled `fastest`; when
     none exists, the quality-oriented option is labelled `fastest` if it is clearly faster (`CloseCallSpeedRatio`), so
     at least two options appear whenever the machine has a choice;
   - at least one **quality-oriented** option: the strongest candidate on quality that does not lose more than
     `CloseCallQualityGap`, labelled `most_accurate`;
   - filled up to the count with the strongest remaining candidates (`balanced`).
   Every variant carries `rank` (1 = the recommendation, then the alternatives best score first) and `gap` (score
   points below the recommendation), so the caller can judge how illusory a low-ranked option is and drop it. Each
   alternative keeps its coded trade-offs against the recommendation. The plan note `ranked_options` says the options
   were produced this way (instead of `close_call`). A machine with a single candidate returns no alternatives (empty
   list), as before. Without the parameter the close-call behavior of ADR 0016 is unchanged.
2. **Fallback quality rule.** A fallback is proposed only when it beats the main model on quality by at least
   `Weights:Ranking:FallbackQualityGap` (default 0 = strictly better), measured on the quality without the soft speed
   factor - even when that makes it slower. Exceptions: the running fallback stays judged by keep-or-switch while
   nothing measures it to be weaker (the operator's running model is not silently dropped; with benchmark data on
   both sides the measured quality decides, ADR 0009), and a model whose quality nothing shows remains excluded as
   before. Candidates dropped by this rule are listed in `plan.filtered` as `fallback_not_better_than_main` with both
   quality values; when that is the only reason no fallback remains, the plan note `no_better_fallback` is added
   (besides `no_fallback`), so callers can tell "nothing better exists" from "nothing fits".

## Consequences

- Callers ask for a fixed count (aipc: 3) and filter the tail by `rank`/`gap`; the UI can show quality and speed
  graphically because every variant carries `quality`, `tok_s` and `gap`.
- The fallback no longer drags the chain down to a model no stronger than the main one; on machines where no
  candidate is stronger on quality, `no_better_fallback` tells the operator why.
- `proposals` is a request knob only; the stored state, apply and revert are unchanged (choosing a variant is an
  ordinary apply with its `name` as main).