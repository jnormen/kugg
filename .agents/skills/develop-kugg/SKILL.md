---
name: develop-kugg
description: Develop, diagnose, review and verify Kugg itself, including its dashboard, engine and embedded factory content.
---

# Develop Kugg

Use the [repository contract](../../../AGENTS.md) for scope, architecture and test requirements.
Choose the relevant path below. Finish with the result, evidence and any remaining gap.

- **Question or review only.** Inspect the requested behaviour and its direct consumers.
  Answer with evidence. A read-only investigation needs no build unless needed to verify the claim.
- **Small change.** Find the entry point, verify the affected result and stop.
  Avoid unrelated cleanup.
- **Bug or design change.** Follow [Challenge the solution](../../../AGENTS.md#challenge-the-solution).
  Start with the closest existing test or add the smallest missing one. Preserve the
  original failure and check the neighbouring success.
- **Full Code Health.** Use the [assessment rules](../../../AGENTS.md#interpreting-code-health)
  only for a requested assessment or a board requirement. Check `git status --short`
  and the reviewed SHA before using the committed inventory. Never report a HEAD
  score as coverage of local edits.

## Where to look

- **Dashboard.** Start in `tests/Kugg.Browser.Tests/Workflow`. The fixture runs this
  checkout in an isolated home. Exercise the action and check what the user sees next.
- **Runner or protocol.** Follow the affected CLI, MCP or server call to the runner.
  For saved state, trace the real writer, reader and restart. For polling or transport,
  check relevant limits, idle and concurrent clients and lost responses.
- **Template.** Inspect the installed board, member skill, guidelines, column instructions
  and overrides. Compare actual prompts with routes. Distinguish scripted decisions
  from observed model behaviour. A template-only failure may belong in YAML or skills.
- **Shipped skills.** Read the sibling `GUIDE.md` and affected references. Check changed
  decisions, owner questions, examples and diagrams using the guide alone.
- **Reviewer tooling.** Exercise missing evidence, a known fault and a clean control.
  [health_blind.py](../../../tools/stability/health_blind.py) supports offline
  `--summarize PATH` on saved events. Its optional `--live` comparison uses nine
  quota-consuming Codex runs on synthetic data. Obtain approval first.

## Finish a change

Check affected consumers and follow the [build requirements](../../../AGENTS.md#standalone-build).
For a completed user-visible change, add or update one short English line in
[release notes](../../../docs/release-notes.txt) with `[new]`, `[improved]` or `[fixed]`.
Omit internal work and unverified claims.
