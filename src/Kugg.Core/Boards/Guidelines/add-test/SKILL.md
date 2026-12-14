---
name: Test conventions
description: "Write focused tests and make them selectable for regression, smoke and health checks using the project's runner."
access: read-only
tools: Read, Grep, Glob
---

# Test conventions

Take expected values from the agreed behaviour independently of the implementation. For a product bug keep the original failing case intact and fix the code. Correct a test only when the contract proves a test defect. Preserve the original failure, cite the rule and show the corrected check fails on wrong behaviour and passes on correct behaviour. Ask when the rule is unclear.

Find the nearest existing test. What realistic failure would a new case catch that it misses? Reuse adequate coverage. Extend a case when the same action needs another observable assertion. Use named data rows for inputs that exercise distinct boundaries with the same setup and expected rule. Keep separate cases when the failure modes or setup differ.

Choose the smallest existing fixture that reaches the boundary where the defect appears. Set up isolated inputs and assert the user-visible outcome, including persisted state when it matters. Show how the previous behaviour fails the assertion.
Assert exact wording, call order or a whole snapshot only when that detail is part of the contract. Preserve required test layers and regression cases even when their happy paths look similar.
Use deterministic synchronization for background operations. Clean up files, servers and subscriptions.

## Suite selection

Classify every new test using the project's runner-native tags, traits, groups or suite configuration. Recheck membership when changing a test. Map existing names to these roles. When no convention exists, mark each new case explicitly as Regression, add applicable subset tags and document the actual selection commands beside the project's test instructions.

| Suite | Include | Typical target |
| --- | --- | --- |
| Regression | All tests, including Smoke, Health and legacy cases without tags. Keep the full run unfiltered across all required projects. | Local or isolated test environment |
| Smoke | A small, fast, deterministic subset proving critical paths. Use isolated synthetic data and clean up any writes. | QA |
| Health | Bounded, read-only availability or readiness probes with a timeout. Include setup and teardown in the safety check. No business writes, customer data or external side effects. | Test or QA, eligible for separately authorized production monitoring |

Use multiple memberships for one test where useful. Keep unit tests local and supply deployed targets through project configuration. Never default to production. Production requires an explicit target and a positive Health-only selection. Never fall back to the full suite when a selection is empty or unsupported.

Verify membership with local discovery or isolated results, including exclusions from narrower suites. For example, an order submission may qualify for Smoke in QA but must be absent from Health. Run the focused case and its surrounding suite using the project's documented runner on an authorized target. Report any selection the harness cannot express or verify.
