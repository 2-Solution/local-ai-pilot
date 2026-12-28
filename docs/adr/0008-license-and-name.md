# 0008 Apache-2.0, NOTICE, the name LocalAiPilot

Status: accepted 2026-12-25; the name is replaced by [0020](0020-the-name-localai-wizard.md)

## Context

The service leaves aipc as a public repository of 2Solution GmbH. Working names were "Model Advisor", "ModelGuard"
(rejected: taken in AI security, and "Guard" already means the injection Safe Guards in aipc) and "Localevate". The
operator wanted a name that says it is about improving local AI.

Existing software checked: the names were searched on GitHub; "ModelGuard" is used by a USENIX Security paper and
several model scanners; "LocalAiPilot" had no conflicting project. LocalAI's own name is used only to say what it works
with.

## Decision

- Name **LocalAiPilot**, namespaces `TwoSolution.LocalAiPilot.*`, image `ghcr.io/2-solution/local-ai-pilot`.
- **Apache License 2.0** with a NOTICE that names 2Solution GmbH (Section 4(d)), the third-party material (whichllm
  name table MIT, Every Eval Ever schema MIT) and the data sources (Epoch AI and LMArena CC BY 4.0, BFCL Apache-2.0).
- README and NOTICE say "Works with LocalAI; not affiliated with the LocalAI project."
- No own UI; a UI built on LocalAiPilot follows its product's style guide (aipc: docs/STYLE-GUIDE.md, aipc ADR 0034);
  an own UI would first need docs/STYLE-GUIDE.md here.

## Consequences

- Every copy keeps NOTICE; values from CC BY sources are shown with their attribution and link.
