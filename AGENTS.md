# Kugg architecture contract

Use the [development skill](.agents/skills/develop-kugg/SKILL.md) when working on Kugg itself.
Factory jobs follow the build, conventions and verification tools of the repository on the card.
For planned Kugg work, start at the [current handoff](docs/spec-delad-server.html#nasta-session)
and record progress and remaining checks there. Older notes provide background.

## Before implementing or reviewing a change

- YAML, skills and instructions define the workflow. Users can rename, remove, reorder
  or combine steps and members. Keep PR, CI, review and release policy out of the
  engine, schema and loader. Never infer a step's purpose from name, skill or position
  or insert hidden actions.
- Validate references, execution modes, confined paths and protocol integrity.
  Preserve lease ownership, atomic writes, exact source checks and repository policies.
- Derive permissions and tools from declared `access`, `tools`, `model`/`models` and
  `skills` metadata. Keep boards, steps, skills and editors independent of CLI and
  provider. Respect runner choice and existing YAML settings. Keep provider flags
  in adapters. Never prescribe reasoning effort in shipped skills.

## Challenge the solution

Identify the requested result, its independent basis and what must stay unchanged.
Use only the checks relevant to the task, plus the required build for changes.

- **Affected consumers.** Before editing, trace direct and indirect consumers,
  including installed template variants, test agents and UI flows. After the last
  relevant edit, run the smallest check covering each affected consumer, including
  cases outside normal CI. Reuse results only while their inputs remain unchanged.
  Record any gaps before commit. The push hook is the final safeguard.
- **Test boundaries.** Test generic behaviour with independent fixtures. Check
  shipped assignments, handoffs and policies on the installed templates. Script
  agent decisions explicitly and verify observable results independently. Avoid
  coupling to wording, titles, step names or layout unless part of the contract.
  Use a browser for user interaction and rendering. Cover distinct risks without
  multiplying every combination of templates, steps and skills.

- **Behaviour change.** Start with a failing check at the affected boundary. Preserve
  the trigger, show the check rejects a realistic fault and verify a healthy case.
- **Suspected bug.** Predict how a plausible alternative cause would differ. Run the
  smallest distinguishing check and record the result, even if it refutes the diagnosis.
  After two failed corrections of the same fault across visits, stop that approach.
  Keep the prediction and observation and run a new distinguishing experiment before editing again.
- **Structural or recurring problem.** Compare a local fix, moving responsibility and
  removing the mechanism for correctness, recovery, compatibility, simplicity and testability.
- **Review.** Limit findings to the requested area and affected consumers. When comparing
  revisions, name both and use the same checks. Track introduced, worsened, existing,
  resolved and reopened risks separately from disproved leads and unknown history.

Stop when the requested outcome and confirmed in-scope fixes are verified. Record
unrelated leads separately. Explain any necessary expansion before widening scope.
Continue independently unless a decision, resource or authority is missing.

## Completion evidence

- **Engine, schema or routing.** Test fresh execution and recovery on a factory with
  arbitrary names, custom skills and instructions, reordered or combined work and
  no template PR strategy. Reject template-dependent runtime decisions. Update the
  handbook contract for protocol changes.
- **Skills.** Keep task, inputs, criteria, result and linked diagrams together.
  Check reuse on another board. Test reported outcomes and board routing independently
  of wording. Assignments, destinations and approvals belong to the board.
  Update the sibling `GUIDE.md` and check changed paths for shipped skill behaviour.
  See [Document a reusable skill](docs/workspace.md#document-a-reusable-skill).
- **Management UI.** Pair Add, New, Create, Import and Upload with visible Delete
  for owned items or Remove/Disconnect for links in the same view. Preserve external
  files. Explain effects, allow cancellation and require exact workspace and board
  names for removal, rechecked by the server. Test creation, cancellation, rejection
  and removal including narrow layouts.

## Interpreting code health

Use full repository Code Health only when requested or required by the assigned
board. The shipped Review requires a complete assessment and 10/10. Return all
confirmed risks including existing debt with evidence, fixes and verification.
This gate belongs to that board.

For a full assessment follow [Repository Code Health](src/Kugg.Core/Boards/Skills/review/repository-health/SKILL.md).
Identify the exact commit. The scorer excludes uncommitted changes. Account for
modified, staged and untracked files separately and state any coverage gap.
Check the inventory, exclusions, full `--details` and `--plan`. Read every included
file afresh, challenge the evidence per file and recheck prior findings.
Report production and tests separately. Keep the original score, follow moved
responsibilities and flag gains from splitting files. Judge actual maintenance
risks, regressions and coverage in context.

## Standalone build

For every changed tree, including documentation, skills, templates and diagrams,
run `pwsh -NoProfile -File tools/check-ci.ps1` on the final tree before reporting
readiness. This includes Release, non-browser tests, Python helpers and the CI
browser selection. Run without asking. Require exit zero and both project summaries.
Run focused checks for affected behaviour outside CI. Check documentation diffs and
links. Report commands, counts, skips and gaps. Run one test command at a time,
including across WSL.

Never narrow CI. Investigate failures before rerunning. Capture intermittent
or order-dependent failures, reproduce the triggering state in a regression test,
fix the cause and rerun. Report blockers without claiming readiness. For CI changes
exercise the affected branch on the runner OS under the triggering conditions,
including duplicate PATH entries for Linux Chrome discovery.

**Deep tests.** For substantial changes offer basic or deep checks with scope
and duration. Beyond CI, require explicit approval for broad scenarios, exception
matrices, a full browser suite or another browser. For approved full testing run
`pwsh -NoProfile -File tools/check-ci.ps1 -FullBrowserTests` once in place of basic CI.
Use stable Chrome on Windows and Linux, WebKit on macOS. If missing, build Release
and run `pwsh -NoProfile -File tests/Kugg.Browser.Tests/bin/Release/net11.0/playwright.ps1 install webkit`.
See [test setup](README.md#run-the-tests).

**Push.** Wait for all required checks, including the full platform browser suite
for dashboard changes. Obtain any outstanding deep-test approval first. Smoke tests
alone are insufficient. Before declaring push readiness verify the exact outgoing
committed tree with [tools/pre-push](tools/pre-push). Use the hook or run it manually
if absent. It tests a clean copy of each outgoing tip and verifies both packages.
When pushing a clean final commit, the current hook runs the full check-ci.ps1
on that exact tree. Count this as the standalone build for that tree and report
the package checks separately. Keep the standalone check for uncommitted changes
or a hook that does not run full CI. Never bypass a failed check.

Keep all build inputs, Docker context and Aspire working directory under the solution
root. Shared embedded content lives in `src/Kugg.Core/Boards` under `Skills`,
`Guidelines` and `Chat/factory`. Check packaging with `FactoryArchitectureTests`
and consuming board tests when affected.

## Incidents

Read [incidents](docs/incidents.md) before simplifying checks or removing rules.
For an owner-facing fault or a test catching a change that would break a rule,
record what happened, the cause and the rule, newest first.
