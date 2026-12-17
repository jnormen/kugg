# What will count as done?

Specification turns a request into a short agreement about what someone must be able to do and how they will know it worked.

For code changes, use the AI-native code guideline when assigned to identify the entry point, affected contracts and a focused check.

## What it uses

The request, intake report, project constraints, nearby implementation and decisions already made by the owner.

## How it works

```text
Describe the goal and its limits
              ↓
Pair each promised behaviour with a check
├─ Clear, low-risk, within authority → ready to build
└─ Inferred scope, unresolved choice or elevated risk → owner approval
```

## Example

For “remember my filter”, the agreement might say to select a filter, reload and see the same choice. Remembering it on another device is a separate promise for the owner to decide.

## Technical detail

Writes `spec.md` with identifiable acceptance criteria such as `AC-1`, verification methods and material decisions. `READY_TO_BUILD` and `OWNER_APPROVAL_REQUIRED` communicate the assessment.
