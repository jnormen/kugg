---
name: develop-kugg
description: Implement and verify features or fixes in the Kugg source repository. Use when changing Kugg itself, including its dashboard, engine or embedded factory content.
---

# Develop Kugg

Find the public entry point and an existing test that reaches the reported behaviour.
Use the requested outcome or the incident's reproduction to establish what that test should observe.

## Test the diagnosis

1. Write down the actor, action, promised result, source of that promise and scope.
   Treat the proposed fix and current implementation as hypotheses. Keep the
   original case, affected consumers and assigned corrections in scope.
2. Predict what a competing cause would do differently. Try to break your preferred
   explanation at the public boundary before editing. Check a neighbouring success.
   Keep the input, expected and actual results, revision and any contrary evidence.
3. For recurring or structural faults compare a local fix, moving ownership and
   deleting the mechanism. Apply the same correctness, restart, compatibility,
   complexity and test criteria to each. Choose the simplest option that holds.
4. Work test first for behaviour changes. Observe the relevant failure, make the
   change, rerun unchanged, then simplify and rerun. Show which realistic wrong
   result the assertion rejects. Use an isolated faulty control when needed.
5. On the second failed correction of the same fault, including earlier visits,
   record the failed prediction and observation. Change hypothesis or construction,
   run a distinguishing experiment and only then edit again. Escalate an unresolved
   decision or missing prerequisite with the evidence. Never retry for a green run.
6. Compare like-for-like scope and checks at named revisions. Match the same risk
   across renames and splits. Report introduced, worsened, existing, resolved and
   reopened findings separately from disproved leads or unknown history. Verify
   closure at the original boundary. Hand off every confirmed correction with its
   location, consequence and check. Keep unrelated hypotheses out of the fix.

For Code Health, use the packaged review/repository-health skill for the full tree.
Distinguish its verdict from the change comparison in review/code-health. Reconcile
the inventory with Git, check every exclusion and read the complete measurement
output. Use the same `--plan` and report commands as the factory. Read every file afresh.
Check the cited line, challenge and result. Revisit all prior findings.
Test the reviewer with incomplete evidence and a known defect as well as a
clean control. A valid report format alone cannot establish that the claims hold.

For a manual comparison [health_blind.py](../../../tools/stability/health_blind.py) takes `--live` for nine quota-consuming CLI runs on synthetic data. Use `--model` to pin the reviewer. Without that flag the CLI selects the model. The probe supplies the checklist, measurements and source inline, hides the answer key and scores the returned checks. Inspect the saved answers for rounding, a time-unit mismatch, exact fits and a self-comparing assertion. The equivalent box-count formula must stay clean. Compare both verdicts and missed or spurious findings. Run with `--summarize PATH` on the saved events.jsonl to compare token counts offline. Input includes any provider cache hits. Output includes reasoning. This measures the review batch, excluding other factory steps and tool interactions.

For a review, trace each durable value from its production writer to its reader and through restart.
Check whether a test supplies a value that the real caller never writes. Compare limits and deadlines
across the client, server, proxy and storage. Follow a polling cycle with several runners and tabs,
including an idle cycle and a lost response. Label measured results, code observations and estimates
separately. Check the same paths against the factory contract and the shared-server plan.

- **Dashboard.** Start in `tests/Kugg.Browser.Tests/Workflow`. Its browser fixture launches the server built from this checkout in an isolated home. For a state transition, exercise the action and assert what the user sees next. For example, a test of a silent runner needs to observe the already-open view as time passes.
- **Release notes.** For each completed user-visible change, write one short English sentence describing the result for users. Add or update one line in [the release notes file](../../../docs/release-notes.txt). Start it with `[new]`, `[improved]` or `[fixed]` for the appropriate group. Omit internal work and unverified claims. The release workflow publishes the lines in the handbook with a version and date.
- **Runner or workflow protocol.** Trace the operation through its caller in the CLI, MCP or server. Use the custom-board and recovery cases described in the root contract. Treat a failing test that only uses the shipped board as a reason to check whether the defect belongs in that board's YAML or skills.
- **Shipped defaults.** Inspect the member's primary skill, assigned guidelines, column instructions and any Enterprise override. Use the installed-board tests to check the instructions a worker actually receives. For behaviour claims about the model, distinguish a scripted route test from an observed agent run.
- **Reader guides for shipped skills.** When editing a skill under `src/Kugg.Core/Boards/Skills` or `Guidelines`, read its sibling `GUIDE.md` alongside the instructions and any referenced files you change. If the task, inputs, decision conditions, owner questions or results change, update the affected guide text, diagram and example in the same change. Before finishing, walk each changed path using the guide alone and check its answer against the instructions. For example, if a skill now asks the owner where it used to reject a request, the guide should show what triggers the question and what the owner is asked.

Follow the [test scope in AGENTS.md](../../../AGENTS.md#standalone-build). Run focused checks while editing. Before completion run `pwsh -NoProfile -File tools/check-ci.ps1` on the final tree and verify both project summaries and the exit code. This is mandatory basic testing. Ask before additional deep testing. When a fault recurs, look for the misleading example, interface or missing assertion that allowed it to recur.
