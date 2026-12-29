# What will count as done?

Specification turns a request into a short agreement about what someone must be able to do and how they will know it worked.

For code changes, use the AI-native code guideline when assigned to identify the entry point, affected contracts and a focused check.

## What it uses

The request, intake report, nearby implementation and decisions already made by the owner. It also reads the project’s `AGENTS.md` and the rules, decision records and skill files linked there. Those choices come before Kugg’s general guides.

## How it works

```text
Describe the goal and its limits
              ↓
Separate required behaviour from implementation choices
Settle the tests
├─ Project rules, existing tests or an earlier answer decide → follow them
└─ Nothing decides → ask about framework, levels and when they run
Settle the observability
├─ New service → errors, logs, traces and metrics are included as standard
└─ Existing service that lacks them → ask: in this job or a separate one
              ↓
Pair each promise with a check, a plausible failure and a neighbouring success
├─ Clear, low-risk, within authority → ready to build
└─ Inferred scope, unresolved choice or elevated risk → owner approval
```

## Example

If the requirement is to see new activity after the history fills, ask for a new event after the limit and a quiet refresh with no repeats. The storage layout remains a design choice unless the contract specifies it.

A new .NET service has no tests and no rule about them. The question recommends xUnit, unit and integration tests now, and end-to-end tests once there is a user journey. Answer “ok” or change a line. The builder saves the decision in the repository, so the next job does not ask.

For “remember my filter”, the agreement might say to select a filter, reload and see the same choice. Remembering it on another device is a separate promise for the owner to decide.

## Technical detail

A complete request can use the assigned short format without restating the same agreement in prose. Writes `spec.md` with identifiable acceptance criteria such as `AC-1`, verification methods and material decisions. `READY_TO_BUILD` and `OWNER_APPROVAL_REQUIRED` communicate the assessment.
