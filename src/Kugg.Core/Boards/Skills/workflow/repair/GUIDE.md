# Fix a demonstrated fault

Repair corrects the cause of an already confirmed problem. It shows what happened before and after the change under comparable conditions.

## What it uses

The diagnosis and baseline, agreed criteria, current findings and the card’s working copy.

## How it works

```text
Include new tests in Regression → check applicable Smoke and Health selectors locally
             ↓
Repeat the original trigger with isolated data → capture failure
             ↓
Compare the observed failure with the agreed contract
├─ Product defect → fix the code and repeat the unchanged check
├─ Demonstrable test defect → correct only the faulty part and verify both controls
└─ Ambiguous or conflicting evidence → ask before editing
             ↓
Review the diff for clarity → check a neighbouring case → commit and report
Conflicting diagnosis or wider scope → ask
```

## Example

An order total of 90 instead of the agreed 100 calls for a code fix. Changing the assertion to 90 hides the bug. If the agreed discount actually requires 90 and the test omitted it, cite the pricing rule. Show that the corrected check accepts 90 and rejects an undiscounted 100.

If the first retry creates a duplicate order, repair exercises that exact retry again. It also checks that a genuinely new order still succeeds. These writes belong in isolated Regression. A fast critical path may also qualify for Smoke. Health permits only bounded read-only probes.

Name the check `orderAlreadyExists` and skip the comment that repeats it. A brief comment can explain why a timeout may still mean the provider accepted the order. Preserve required documentation and directives. Keep debugging history in the report.

## Technical detail

Reuse an existing regression test that fails for the diagnosed reason. Add one only for a missing case. Keep the failing input, expected result and selection intact for a product fix. Document any separately proven test defect and its controls. A measured issue gets a repeat measurement and the agreed guard. The report includes the commit, changed paths, test names, selectors, actual target and before/after evidence.

Identify each affected technology using the project-stack guide when assigned. When detection is unavailable, confirm tools and commands from the repository. Reproduce the original failure in the applicable environment.
