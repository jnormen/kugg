# Make the agreed change

The builder changes the product and shows which parts of the agreement it could verify. Its report lets a reader trace each promise to a result.

For code changes, use the AI-native code guideline when assigned to keep the rule and its verification easy to find. Preserve repository boundaries.

## What it uses

Use the agreed specification, open findings, the card’s working copy and the project’s own conventions and test tools. Conventions come from `AGENTS.md` and the files it links, and go before Kugg’s general guides. Select supporting guidance only where it applies to the affected projects.

The agent checks the assigned branch and reports target changes. It preserves recovery work and uses only the agreed files from earlier steps. A newer target does not authorize rewriting the branch.

Build & test applies its assigned test checks every time. The builder chooses other guides from the task and the actual diff, then checks again after corrections. For example, changing a form can require UI, UX and endpoint guidance together. A spelling fix in a guide still needs the relevant examples and links checked. Elevated risk or repository policy triggers mutation checks. An update to the base branch alone does not call for conflict resolution.

For agreed wording, the builder checks the wording, paths, commands and links. Any change to behaviour, build inputs or generated files needs clarification. Required checks still apply to the exact content committed.

## How it works

```text
Read the agreement and each requested correction from the returning visit
Preserve hosted request IDs and check scope
├─ Unclear or conflicting requirement → ask for a decision
├─ No agreed tests and no test project → ask about framework, levels and when they run
├─ Behaviour change → reuse or add a saved test and observe the intended failure
├─ Proven test defect → correct separately and demonstrate both controls
└─ Cleanup → establish passing coverage first
Structural or recurring problem → compare repair, moving ownership and removal
Two unsuccessful fixes → record contradiction and test another explanation before editing
No safe option → ask for the missing decision
Implement → pass the unchanged valid case → simplify and rerun
Service, API or worker → handle errors once, add useful logs, traces and metrics
Running app → launch this revision, act as the user, observe the result and stop it
Check Regression membership and applicable Smoke and Health selectors
Build affected projects, run required tests and inspect results
Review the diff, commit only when requested and report each correction with evidence
```

## Example

One report requests a clearer name and another reports duplicate charges. Preserve both references. Run existing checks around the rename. First reproduce the duplicate, then fix it and rerun the unchanged case. If two delays fail, compare request identities across retries before trying another change. Build and report both results.

Use `hasUnsavedChanges` for the condition that triggers a warning. A comment saying “check for unsaved changes” adds nothing. If a browser loses the last edit when the form closes, a short explanation of why the save must finish first can prevent a regression. Keep required documentation and directives. Put the work history and verification details in the report.

If reopening a form drops the saved value, fix persistence and keep the original expectation. If the test opens a different account by mistake, show which account the requirement specifies, correct the fixture and demonstrate that a lost value still fails the test.

If a reviewer asks for a failed-save case, link the correction and its result to that request ID on the same branch. Ask about conflicting scope. For a remembered filter, a save test alone leaves reload unverified. If a browser test already selects the filter and reloads, extend it to check the restored selection. The same run can prove both criteria if it checks the selection before and after reload. A separate check of the private storage key would make a harmless refactor fail. Before reporting, start the app from this revision, select the filter, reload and see the selection restored. Then stop the instance you started.

Tests are saved in the repository. A script beside the job report can add evidence but disappears from the next change, so it never replaces them.

An endpoint that places orders gets a counter tagged with the outcome, accepted or rejected. The order number goes on the span and in the log, because a tag with one value per order would create a new time series for every order. OpenTelemetry is the standard when the project has not chosen something else.

Saving a filter writes data. A new test belongs in Regression and might also qualify for Smoke if this is a fast critical path. Health is reserved for bounded read-only readiness probes.

## Technical detail

The step supplies the agreement and decides whether to record architecture decisions, commit or publish. Without a commit assignment, leave the changes for the next operation. Reuse a failing regression test when it covers the bug. Simplification applies only to additions on this card. Preserve existing coverage and the original failure. For a corrected test record the independent requirement, minimal change and both control results. When the assignment supplies an evidence table, use it once instead of a second acceptance section. The report links each `AC` to an observed result and records commands, findings handled and any gaps.

Report suite memberships, runner selectors, actual targets and results. Use isolated test data. Selecting a suite grants no permission to contact a live environment.

Identify affected projects before implementation. Use the assigned project-stack guide when available, otherwise inspect local manifests and CI. Include consumers in mixed changes. No detector result can authorize a command or establish coverage.
