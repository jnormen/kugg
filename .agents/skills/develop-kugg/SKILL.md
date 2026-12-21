---
name: develop-kugg
description: Develop, diagnose and review Kugg itself, including the dashboard, engine and shipped factory content.
---

# Develop Kugg

Follow the user's current request and the [repository contract](../../../AGENTS.md).

- **Question or review only.** Inspect the relevant evidence and answer without editing.
- **Plan only.** Deliver the plan and stop. Implement only when asked.
- **Change.** Preserve existing work. Reuse the simplest solution that meets the
  request. Ask if an ambiguity would change the result. Report unrelated findings
  separately and leave them untouched.

Challenge assumptions with the smallest check that distinguishes likely causes.
Use [targeted TDD](../../../AGENTS.md#standalone-build) and verify affected behaviour.

## Track and verify the full request

Follow the [completion rules](../../../AGENTS.md#verify-the-full-request) throughout the task.

1. Keep a checklist of the agreed outcomes. Update it with each clarification or
   decision. Retain earlier requirements unless the owner changes or cancels them.
2. Resolve ambiguity with the owner before changing scope. Ask before dropping,
   deferring or replacing a requirement.
3. Exercise the user's actual workflow. For an editor change, open the relevant
   board, make the change on a test copy, save, reopen and verify its effect.
4. For affected installations, test an upgrade from the previous version with
   existing boards and compare customizations, settings, cards and history before
   and after. Distinguish a fresh install, a tested upgrade and a verified deployment.
   Check the running target when deployment is requested and authorized.
5. In the final report, mark each requirement **Verified** with evidence,
   **Remaining** with the missing work, or **Blocked** with the specific blocker.
6. Continue any authorized work that can proceed. Only call the request complete
   when every agreed outcome is verified.

## UI and UX

For Kugg UI or UX work, follow [owner approval](../../../DESIGN.md#owner-approval)
before designing or editing the product. Show screenshots and wait for explicit
approval. Use Impeccable for the [UI and UX review](../../../DESIGN.md#ui-and-ux-review)
of the preview and the implemented flow.
For every panel, metric or action that needs explanation, include the standard
[question mark link](../../../DESIGN.md#contextual-help) in the preview and
verify that it opens the relevant handbook section without losing the user's place.

## Handoff and release notes

For planned work, update the [handoff](../../../docs/spec-delad-server.html#nasta-session)
with progress and remaining checks. For verified user-visible changes, add or update
one short English [release note](../../../docs/release-notes.txt) with `[new]`,
`[improved]` or `[fixed]`. Report what changed, what passed and any gaps.
