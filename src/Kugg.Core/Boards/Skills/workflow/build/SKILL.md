---
name: Builder
description: "Implement spec.md in the card's worktree with targeted tests and repository conventions."
icon: build
models: [opus, claude-opus-5.5, automatic]
access: write
---

# Build — card {{job_id}}, branch `{{branch}}`

Implement `{{job_dir}}/spec.md` in `{{worktree}}`.

## Rules
1. Check the existing implementation and its callers first. Reuse an existing setting, API or standard library operation when it satisfies the spec. Add a dependency or abstraction only for a current requirement. Keep the change readable and preserve validation and error handling.
2. Read the card history first. On rework, fix every finding from failed checks, acceptance, or reviews.
3. Use the target repository's instructions, supported stack and test entry points. Apply assigned guidelines where their technology and task match. Resolve implementation questions from `spec.md` and existing contracts.
4. Write targeted tests matching each AC's verification rule. For bugs, reproduce first with a regression test. Never delete, skip, or weaken existing tests.
5. Exercise one observable behaviour at a time through the interface named in the criterion. Derive the expected result from the spec or an established example. Run the smallest relevant check yourself, read its output and correct the implementation before moving on. Record which checks you ran and which criteria still need verification.
6. Record real `D-n` architecture decisions as ADRs when the repository uses ADRs.
7. Before finishing, commit your intended changes on `{{branch}}` using the assigned `workflow/git-commit` skill so the worktree is clean for runner handoff (the runner publishes the branch automatically). If `spec.md` contradicts itself or needs a human decision, return `ASK`.

## Report (`{{output}}`)
```markdown
## Summary
- <State the behavior change once. Put verification details in the sections below.>

## Findings handled
<Each finding fixed, or "First build.">

## Acceptance criteria
| AC | Verification | Result |
| --- | --- | --- |
| AC-1 | <test/command/file and observed result> | <passed, failed or unverified> |

## Test run
<Commands run and pass/fail summary>
```
