# Would the tests notice a new fault?

Exercise changed decisions selected for their impact, within a stated time budget.

## What it uses

The tested revision, changed lines, risk evidence, isolated passing baseline and the repository's configured mutation tool.

## How it works

```text
Pin the revision and select risky changed decisions
├─ No applicable tool, safe target or testable decision → UNMEASURED
└─ Run a bounded measurement and recheck the revision
   ├─ Empty, incomplete or stale → UNMEASURED with any partial findings
   ├─ Observable survivor or uncovered fault → FAIL with missing assertion
   └─ Complete and all observable faults caught → PASS
```

## Example

Changing an age check from at least 18 to over 18 should fail at 18. A surviving mutation needs a boundary assertion. An interrupted tool run leaves a gap.

## Technical detail

Report the scope, commit, version, command, evidence path, counts and exclusions. Explain equivalent changes. Timeouts and ignored mutations do not count as kills. Use an existing tool without downloading software or editing the checkout manually.
