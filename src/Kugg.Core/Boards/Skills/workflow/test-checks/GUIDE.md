# Did the project’s required checks pass?

This skill runs the checks the target project requires and records evidence another person can inspect. It answers which revision was checked and what actually happened.

## What it uses

The complete change, repository commands, project instructions, board requirements, runner selections, authorized targets and the revision under test.

## How it works

```text
Identify the revision and required checks
├─ Only eligible documentation → record justified skips
└─ Code, build input or uncertainty → inspect selectors, fixtures and targets
   ├─ Required target or authorization unclear → ASK before contact
   ├─ Missing membership or unsafe, empty or unverified required selection → FAIL
   └─ Confirmed safe selection → run required checks
                         ↓
Missing evidence, failed check or forbidden change → FAIL
Bug fix → verify original failure and unchanged passing regression
Test correction → verify independent contract and passing and failing controls
Hidden failure or unsupported correction → FAIL even if the suite is green
Required architecture or test evidence absent → FAIL
Verified change → DOCS_ONLY if eligible, otherwise assess impact
├─ Elevated executable change and distinct route available → HIGH_RISK
└─ Otherwise → PASS with the risk recorded
```

## Example

A retry produced two orders. Changing the expected count from one to two or using a mock that suppresses the retry hides the defect. Report FAIL. A fixture that submitted two different order IDs by mistake can be corrected when the contract requires retrying the same ID. Check the original failure and verify that the corrected test fails for duplicate creation and passes for a single order.

A help page used as build input still needs the build checks. If a browser test ran against a different version of the service, its green result cannot verify this change.

Suppose the full suite contains 80 tests including 12 older untagged cases. A Regression filter selecting 68 loses coverage. A successful QA Smoke run of five critical paths cannot fill the gap. A Health selector that also picks an order submission fails before any production request. If the job requires a deployed check but leaves the target unclear, ask the owner which suite and environment are authorized.

## Technical detail

Captures the full commit and per-test evidence for relevant criteria. Checks protected paths and the diff for accidental secrets or weakened checks. `DOCS_ONLY` is available only when offered and all applicable checks pass.

Check new cases and changed selectors locally where possible. Record suite, selector, target and counts without credentials. List discovered tests separately from executed results. Keep full Regression intact. Smoke covers quick critical paths. Production requires explicit authorization, a confirmed target and a positive Health-only selection of timed, read-only probes without customer data, writes or external side effects, including setup and cleanup. Never widen a failed selection or contact a live target just to verify a tag.

Compare code health at the merge base and tested revision, including boundary checks, dependency cycles and duplication. Report deltas and missing evidence with reason, impact and next check. Optional gaps stay visible. Required failures block success. Append the measured comparison line when applicable. Documentation-only skips explain why no measurement applies.

For example, a green test run on a change to payment retries still calls for targeted mutation testing when available. Other elevated risks include access, data, concurrency, recovery, external contracts, pipeline or dependency changes, justified changes to critical expectations, large changes and uncertain impact. A change that masks a defect fails before risk classification.

Use the assigned project-stack guide for each affected root. Without a usable profile, inspect files and CI directly. The optional [result index](results.py) summarizes one fresh UTF-8 JUnit or TRX file up to 16 MiB. Ordinals point to cases in document order. Inspect the original runner outcome, coverage, failures and relevant assertions even when the index looks clean. Unsupported formats require direct inspection.
