# Automatic review replay on 25 December 2026

One Dark Factory job changed the public order JSON contract across API, Web, Contracts and Mobile. Five specialists reviewed the same four open PRs, then one agent checked their evidence together. The final decision on each harness was **OWNER_APPROVAL_REQUIRED**. All four source and target pairs matched GitHub in the final decisions. The trial stopped before merge. The before and after checks found no new comments or submitted reviews.

## What ran

The lab replayed the existing request and the first four visits through publication, checked each checkout and base against the original commits and ran the real CLIs on isolated copies. The trial disabled publication, including the usual combined comment. Reviewers inherited the job harness and requested Automatic. Security requested High. Other agents inherited reasoning.

| Agent | Codex | Claude Code | GitHub Copilot |
| --- | ---: | ---: | ---: |
| Code | 212,366 | 208,691 | 354,948 |
| Security | 221,598 | 205,875 | 80,010 |
| Test | 304,129 | 298,320 | 37,829 |
| Observability | 214,495 | 220,817 | 141,422 |
| Code Health | 201,927 | 186,148 | 147,651 + 160,961 |
| Review decision | 897,218 | 437,317 | 167,433 + 115,915 |
| **Tokens including repairs** | **2,051,733** | **1,557,168** | **1,206,169** |
| Earlier run | 2,644,376 | 2,007,878 | 1,557,962, incomplete |
| Reported usage cost | unavailable | $2.70738 | 6.11809 AI credits |

Totals include uncached input, cache reads and writes, and output. The CLI usage records matched the runner counts. Credits and dollars have different units. Codex and Claude each used about 22% fewer tokens than in the earlier run, while their decision steps grew from 624,974 and 344,309 tokens respectively. The earlier Claude run reported $4.59845. The earlier Copilot comparison included a follow-up with substitute reports and cannot establish savings.

- Codex used `gpt-6.2-sol` for Code, Test, Observability and Code Health. Security and the combined decision used `gpt-6.3-astra`. All six reported High.
- Claude used `claude-sonnet-5-6` for the same four and `claude-opus-5-6` for Security and the decision. The CLI did not confirm the reasoning level.
- Copilot used `mai-code-2-flash` throughout. Its signed-in catalog offered no selectable model with High. The event and run log recorded the fallback to native Auto with inherited reasoning. No permission denials occurred in the comparison calls including the repairs. The CLI did not confirm a level.

## What broke and how it was checked

The Copilot column combines actual attempts across isolated replays during development. The lab reused the four completed reports and reproduced the rejected delivery to exercise the existing retry. It then restored the five real reports and the exact malformed decision to test the repair. No model usage was counted for restored data. The two successful repairs were separate calls. The comparison does not establish a first-pass success rate.

1. The scorer rejected a README under code checks with no exclusion reason. Only the corrected evidence for all four repositories produced a score. A submitted grade cannot replace the packaged scorer.
2. Code flagged a trailing newline as accepted by the date validator. The decision independently ran that counterexample and disproved it. There was no return to Build.
3. The first owner question contained the correct sources in a table but a malformed source in its heading and two shortened targets. An intermediate correction repaired the IDs but returned PASS despite the public contract. The lab stopped before running merge. A correction now has to retain the approval request for the same visit. The final replay kept the approval requirement. The heading check verifies the source list. Reviewers must still compare the live targets and apply the risk policy on their first decision.
4. Three earlier diagnostic replays used 2,163,804 Copilot tokens. The intermediate unsafe decision used 173,865 more. Including those calls, the entire Copilot investigation used 3,543,838 tokens and 17.913692 AI credits.

## How to interpret this result

The [ECC and Greptile experiments](spec-delad-server.html#greptile) keep specialists separate, require counterexamples, and distinguish the choice of reviewer from the choice of model within a harness. The board remains responsible for route and approval policy. No other harness, graph service or extra agent was added. The adapter uses declared effort, repository count, access and the number of input reports. Unknown families on Codex and Claude use the CLI default. These are heuristics.

Several things changed together, including report delivery, model selection, verification and the lab's publication restriction. Repeat with frozen inputs and a pinned control, changing only one variable at a time. Include deliberately flawed tasks. Compare missed defects, false findings, repairs, approval decisions and cost per verified change. One small green example cannot identify the best model or predict savings.
