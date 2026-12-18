# Kugg architecture contract

Kugg runs user-defined factories. YAML defines their steps, members, skills, models,
instructions, triggers, outcomes and routes. The shipped template is one editable
example. Users may rename, remove, reorder and combine its parts or build a factory
with none of them.

When developing Kugg itself, use the [Kugg development skill](.agents/skills/develop-kugg/SKILL.md)
to find the relevant entry point and exercise the change. Factory jobs take their
build commands, conventions and verification tools from the repository on the card.

When resuming planned Kugg development, use the [current handoff and priorities](docs/spec-delad-server.html#nasta-session).
Record progress and remaining verification in that plan. The historical notes preserve earlier decisions.

## Before implementing or reviewing a change

1. Put workflow strategy in YAML, skills and instructions. The engine must not
   identify an approval, build, review, checks, commit or merge step by its name,
   skill ID or position.
2. Keep the step schema generic. Do not add PR, CI, review-risk or release policy
   to the step runner or loader. No hidden before/after workflow actions.
3. Keep skill capabilities generic and declared in frontmatter (`access`, `tools`,
   `model`/`models`, `skills`). Read-only protection and allowed CLI tools come
   from declared metadata, never from a skill's name.
4. Validate structural contracts: references, supported execution modes, confined
   paths and the protocol. Do not prohibit a user's strategy merely because the
   template uses separate steps or a different ordering.
5. Preserve platform integrity: lease ownership, atomic persistence, exact source
   verification and repository-enforced permissions/policies. These protect the
   execution protocol; they do not choose when a factory approves or merges.
6. Keep boards, steps, skills and their editor independent of a particular CLI or
   provider. A card must be able to use its chosen runner. Do not prescribe
   reasoning effort in shipped skills or expose provider switches as workflow
   controls. Keep tool-specific arguments in adapters. Preserve explicit settings
   in existing user YAML when editing unrelated fields.

## Challenge the solution

- State the user-visible result, the independent source of the rule and what must stay
  unchanged. Separate a requested outcome from a suggested implementation. Code and
  tests can share the same mistaken assumption.
- For a suspected defect, give a credible rival explanation and predict a result
  that would rule out your preferred one. Run the smallest distinguishing check.
  Record the observation even when it overturns your diagnosis.
- For structural or recurring problems compare a local repair, moving responsibility
  and removing the mechanism against the same constraints, including recovery,
  compatibility, simplicity and verifiability.
- After two unsuccessful corrections of the same fault, stop that approach. Across
  attempts and visits retain the failed prediction, actual result and next
  discriminating experiment. Run it before another edit. Continue independently
  when evidence permits. Ask only for a missing decision, resource or authority.
- For behaviour changes start with a failing check at the affected boundary. Show
  that it catches a realistic fault and accepts correct behaviour. Preserve the
  original trigger. A green suite alone cannot prove a particular claim.
- Bound work to the request, its affected consumers and confirmed corrections.
  Distinguish leads from findings. Explain any scope conflict before widening work.
- Compare reviews at named revisions with the same scope and checks. Track introduced,
  worsened, existing, resolved and reopened risks by responsibility and evidence.
  Record disproved leads and unknown history separately. Discovery date alone cannot
  establish when a fault began.

## Completion evidence

When authoring a skill, keep the task, required inputs, decision criteria and result
in its own folder. Keep longer decision diagrams beside the skill and link them
from `SKILL.md` when they clarify a choice. Assignments, destinations and approval
routes belong to the board. Review the skill as if a different board had assigned it.
Check the skill's result against its task and exercise the board's routing with
reported outcomes. Avoid assertions that couple a skill's prose to a board's wording.
When a shipped skill's behaviour changes, update its sibling `GUIDE.md` in the
same change and review the affected decision paths against the instructions.
See [Document a reusable skill](docs/workspace.md#document-a-reusable-skill).

Every user-facing Add, New, Create, Import or Upload action must ship with a
discoverable inverse in the same management view. Use Delete for owned items and
Remove or Disconnect for links. Preserve external files. Explain the effect,
offer cancellation and require an exact name match for workspace and board
removal, checked again by the server. Test creation, cancellation, rejection and
successful removal, including narrow layouts.

For engine, schema or routing changes, run regression tests using a factory with
arbitrary names, custom skills/instructions, reordered or combined work, and
without the template's review/PR strategy. Verify recovery as well as a fresh
run. Reviewers must reject template-dependent runtime decisions even when all
template tests pass. Update the handbook's factory contract when the protocol
changes.

## Interpreting code health

When reviewing Kugg's code health, report production code and tests separately.
Compare the same responsibilities before and after, including moved code. Call
out file splits because a file-based score can improve from regrouping alone.
Keep the tool's original score visible. Judge changes by confirmed maintenance
risks, regressions and coverage. Use the packaged repository-health inventory and
full `--details` results. Run `--plan` and read every included file at the current revision.
Recheck prior findings and record the result of a concrete challenge for each file.
Check per-file evidence and exclusions independently.
The shipped factory's Review requires a complete repository assessment and
10/10 to clear Code Health. Every confirmed risk, including existing debt, goes
back for correction with evidence and a verification method. This gate belongs to
the board. Local build and push checks are specified below.

Check findings against their context. For example, a test with an injected HTTP
handler can exercise the client without network access. A fixture spelling out
expected wire values independently can catch a contract change. Explain these
cases before dismissing a finding. Keep checks for unsafe writes, lost errors,
blocking calls, complex decisions and real dependency cycles.

## Standalone build

**Basic checks include the normal CI build and tests.** Before reporting any
change ready, run `pwsh -NoProfile -File tools/check-ci.ps1` on the final tree.
This is the same script as an ordinary GitHub Actions build. It builds Release,
runs the non-browser tests including the Python helpers and runs the CI selection
in the platform browser. Run it without asking, including for embedded docs, skills,
templates and diagrams. Wait for exit code zero and check both project summaries.
If it fails, fix the cause and rerun. If blocked, report the blocker and do not
claim readiness. Never narrow the CI selection to make a run pass.

Investigate intermittent failures before retrying. Capture the failing state,
fix the cause and add a regression check that exercises that state. A green
rerun alone does not resolve a failure. Address confirmed review findings in
the same change and verify the corrections.

When changing CI or its scripts, exercise the affected branch on the runner's
OS with the triggering environment. For Linux Chrome discovery, include two
PATH entries that resolve to the same executable.

Run one test command at a time on the same machine, including across WSL.
Also run focused tests for affected behaviour outside that selection. Follow
changes through their consumers, including the board editor, handbook, Mermaid
diagrams and generated views. For documentation check the diff and links.
Report the commands, counts, skips and any remaining gaps. Focused checks alone
are useful during iteration and insufficient for completion.

**Ask before deep testing.** For a substantial change, offer the user a choice
between basic checks and deep testing. Explain the scope and expected duration.
Beyond the normal CI selection, run broad board scenarios, exception matrices,
the full browser suite or a second browser only with explicit approval. A dashboard edit alone
does not trigger a full run. If a push requires outstanding deep checks, explain
the requirement and get that choice before starting them. Keep all push gates.

Run one local browser per platform. Run the Chromium suite once using stable Chrome
on Windows and Linux. Use Playwright WebKit on macOS. If WebKit
is missing, build Release and install it once with
`pwsh -NoProfile -File tests/Kugg.Browser.Tests/bin/Release/net11.0/playwright.ps1 install webkit`.
The [test guide](README.md#run-the-tests) covers local setup and release checks.

For approved deep testing, run `pwsh -NoProfile -File tools/check-ci.ps1 -FullBrowserTests`
once. This covers the required CI checks and the full solution including all
browser tests, also for dashboard changes. The five
focused checks in `tools/check-kugg.ps1 -BrowserSmoke` cover session recovery, live updates, editing,
uploads and diagram rendering. They never replace a required full run.
In other shells use the same commands and selection as the script.

Before calling a change ready to push, verify the exact outgoing tree with
`tools/pre-push`. The CI script runs test projects sequentially while the hook
runs them together in a clean directory. Report both results separately.

Before pushing, wait for every required local check to pass, including the full
platform browser suite for dashboard changes. GitHub Actions checks Chrome on
Ubuntu and requires the WebKit smoke tests on macOS before publishing.
Use [tools/pre-push](tools/pre-push) as the Git hook or run it manually on the committed HEAD if the hook is absent. It builds and tests a clean copy of each outgoing tip and verifies both packages. Never bypass a failed check. When a failure depends on test order, reproduce the triggering state in the test itself.

Keep all build inputs under this solution root. The CLI, server and worker share Kugg.Core's embedded content under `src/Kugg.Core/Boards`. Place global skills in `Skills`, workspace defaults in `Guidelines` and the chat launcher in `Chat/factory`. Keep referenced files beside their skill. Check packaging with `FactoryArchitectureTests` and the consuming board tests. The Docker context and Aspire working directory are the solution root.

## Incidents

[docs/incidents.md](docs/incidents.md) lists faults that happened, each with its cause and
the rule it left behind. Read it before simplifying a check or removing a rule. Add an
entry when a fault reaches the owner, or when a test catches a change that would have
broken a rule: what happened, the cause and the rule, newest first.
