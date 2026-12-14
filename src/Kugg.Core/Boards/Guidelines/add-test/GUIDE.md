# Write a check that detects a real failure

This guidance helps the implementer build a small, repeatable test at the boundary where a user-visible fault occurs.

## What it uses

A reproducible failure, an independent expected result, nearby tests, the project’s runner, suite conventions and permitted targets.

## How it works

```text
Establish expected behaviour from an independent requirement
├─ Product is wrong → keep the failing test intact and fix the code
├─ Test is wrong → cite the rule and verify the corrected check on good and faulty behaviour
└─ Unclear → ask for clarification
             ↓
Compare the failure with existing coverage
├─ Already caught → reuse the check
├─ Same action, missing outcome → extend its assertions
├─ Same rule, distinct input boundaries → use named cases
└─ Different setup or failure mode → separate focused test
             ↓
Reproduce the trigger → observe the old failure
             ↓
Check the visible result with isolated inputs
             ↓
Include every new case in full Regression
├─ Fast critical path → also consider Smoke for QA
└─ Bounded read-only availability probe → also consider Health
             ↓
Check inclusions and exclusions locally → run focused and surrounding tests
Unsupported selection → record the gap and avoid a broader fallback
```

## Example

If a test expects two items and only one survives reload, check the contract before touching the test. When both should survive, keep the assertion and fix the loss. When the test accidentally supplies duplicate IDs, prove the fixture error and show the corrected test still detects a dropped item.

If closing and reopening a form loses a preference, extend the existing reopen test to check the value. Checking the sequence of calls to the storage helper would tie the test to one implementation. Keep a separate failed-write case because it exercises recovery.

A fast sign-in check with a synthetic account can run in Regression and QA Smoke. Creating a session rules it out of Health. A timed readiness probe can run in Regression and Health. Neither test needs a duplicate for each suite.

## Technical detail

Reuses the smallest fixture that reaches the boundary. Checks exact wording, call order or a complete snapshot only when promised. Keeps required test layers and regression cases. Uses completion signals for background work and cleans up files, servers and subscriptions.

Use the runner's tags or suite configuration and document new selectors. Full regression includes untagged cases. Unit tests stay local. Configure deployed targets separately. Production monitoring requires explicit authorization, a confirmed production target and a Health-only selection without customer data, writes or other side effects, including fixture setup and cleanup.
