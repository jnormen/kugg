# Make the agreed change

The builder changes the product and shows which parts of the agreement it could verify. Its report lets a reader trace each promise to a result.

For code changes, use the AI-native code guideline when assigned to keep the rule and its verification easy to find. Preserve repository boundaries.

## What it uses

Use the agreed specification, open findings, the card’s working copy and the project’s own conventions and test tools. Select supporting guidance only where it applies to the affected projects.

## How it works

```text
Read the agreement and earlier findings
Hosted corrections → check scope, retain request IDs and verify each fix
├─ Existing assertions prove the criterion → reuse the evidence from a fresh run
└─ Missing failure case or required test → extend a check or add a focused case
             ↓
New test → include in Regression and verify applicable Smoke or Health selectors locally
             ↓
Compare the failure with the agreed behaviour
├─ Product defect → fix the code and rerun the unchanged case
├─ Proven test defect → correct it separately and show it still catches a fault
└─ Unclear expectation → ask before changing it
New cases overlap → simplify and rerun while preserving distinct risks
Review the diff → clarify names and conditions, remove redundant new comments
Agreed work finished → commit and report observations
Contradictory requirement → ask for a decision
```

## Example

Use `hasUnsavedChanges` for the condition that triggers a warning. A comment saying “check for unsaved changes” adds nothing. If a browser loses the last edit when the form closes, a short explanation of why the save must finish first can prevent a regression. Keep required documentation and directives. Put the work history and verification details in the report.

If reopening a form drops the saved value, fix persistence and keep the original expectation. If the test opens a different account by mistake, show which account the requirement specifies, correct the fixture and demonstrate that a lost value still fails the test.

If a reviewer asks for a failed-save case, link the correction and its result to that request ID on the same branch. Ask about conflicting scope. For a remembered filter, a save test alone leaves reload unverified. If a browser test already selects the filter and reloads, extend it to check the restored selection. The same run can prove both criteria if it checks the selection before and after reload. A separate check of the private storage key would make a harmless refactor fail.

Saving a filter writes data. A new test belongs in Regression and might also qualify for Smoke if this is a fast critical path. Health is reserved for bounded read-only readiness probes.

## Technical detail

Works on the card branch. Reuse a failing regression test when it covers the bug. Simplification applies only to additions on this card. Preserve existing coverage and the original failure. For a corrected test record the independent requirement, minimal change and both control results. The report links each `AC` to an observed result and records commands, findings handled and any gaps.

Report suite memberships, runner selectors, actual targets and results. Use isolated test data. Selecting a suite grants no permission to contact a live environment.

Identify affected projects before implementation. Use the assigned project-stack guide when available, otherwise inspect local manifests and CI. Include consumers in mixed changes. No detector result can authorize a command or establish coverage.
