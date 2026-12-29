# Do the tests catch real faults and tolerate harmless changes?

Test review works like an experienced tester. It looks for ways the change can fail without a test noticing, checks that the tests expect the right thing and points out new checks that add cost without protecting anything.

## What it uses

The project’s own test rules from `AGENTS.md`, each promised outcome, the changed code, nearby tests, required checks, test setup, assertions, runner configuration and available selection evidence.

## How it works

```text
Look for saved tests of the changed behaviour
├─ Missing without the owner’s explicit no → request changes
└─ Present at the agreed levels → continue
             ↓
List what should be tested, before reading the tests
├─ A realistic fault that no test catches → request that test with input and expected result
├─ The specification forgot the case and the answer is unclear → ask
└─ The change cannot affect it → skip
             ↓
Plant faults in thought in the most important decisions, and read the mutation report
├─ No test would fail → request the missing check
└─ A test would fail → name it
             ↓
Match a promise to an actual assertion
├─ Product defect → require the unchanged failing case to pass after repair
├─ Test correction → check the independent rule and evidence for both controls
├─ Failure hidden or proof missing → request changes
└─ Expected behaviour unclear → ask for clarification
             ↓
Follow a wrong value from the real writer to the assertion
Compare a faulty control and a valid case, distinguishing predictions from runs
├─ Test would still pass → report the missing check
└─ Test would fail → identify what it demonstrates
             ↓
Compare additions and changed assertions with nearby tests
├─ Distinct risk, required check or regression evidence → preserve it
└─ Apparent overlap or detail outside the contract
   ├─ Concrete cost and equally protective simpler check → report both
   └─ Only a preference or a high test count → no finding
             ↓
Check the runner's actual selections
├─ Missing membership, lost regression coverage or unsuitable Smoke case → report
├─ Unsafe Health fixture or broader production selection → report
└─ Equivalent project names or multiple memberships → accept
```

## Example

An order endpoint has tests for a valid order and an empty basket, and all pass. The reviewer's own list also holds the same order sent twice after a timeout. No test covers it, and the customer would be charged twice. The review asks for an integration test that sends the same request twice and expects one order.

A test injects a saved selection into the reader. If the real writer omits the selection, that test still passes. Ask for a save and reload that fails with the omission and passes with a real write.

A deadline includes second 60. Moving the test input to second 61 can conceal a bug even though the assertion is unchanged. Request changes. If the original test expected rejection at second 60, check the inclusive rule and evidence that the corrected assertion catches an exclusive comparison but passes with the inclusive one.

A successful save can hide a discarded address. A browser test that reloads the address catches that failure even when a unit test already covers validation. Keep both. If a second new browser test repeats the same save and reload just to check the private helper call order, the extra run costs time and a harmless reordering breaks it. Keep the read-back assertion and omit the duplicate scenario. If order is part of a public protocol, preserve that check too.

A readiness check that creates a user during setup is unsafe for production even if the request itself only reads status. Cite the fixture and selector. Verify that only authorized, time-limited, read-only Health probes can reach production, with no customer data, side effects or fallback to the full suite. Smoke covers fast critical paths. Regression keeps every case, including older untagged tests.

## Technical detail

The reviewer reads and reasons but runs nothing. The Mutation tests step runs a real tool for elevated risk, when the project has one. Independent acceptance also tries its own case, and runs it when the risk is elevated.


Looks for bypassed paths, shared state and brittle timing. A finding names the tests, shows the cost or missed fault and explains how to verify the fix. Consolidate only additions from this change. Preserve existing coverage. The reviewer leaves files untouched, distinguishes inspection from execution and reports evidence gaps using the assigned outcomes.
