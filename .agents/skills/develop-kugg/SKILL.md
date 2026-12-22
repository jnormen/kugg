---
name: develop-kugg
description: Develop, diagnose and review Kugg itself, including the dashboard, engine and shipped factory content.
---

# Develop Kugg

Follow the user's current request and the [repository contract](../../../AGENTS.md).

Follow the [main-only workflow](../../../AGENTS.md#develop-kugg-directly-on-main)
for all Kugg development and handoffs. Check the current branch before editing.
Work directly on `main`. A push request always targets `origin/main`. Never
create a side branch or open a pull request.

- **Question or review only.** Inspect the relevant evidence and answer without editing.
- **Plan only.** Deliver the plan and stop. Implement only when asked.
- **Change.** Preserve existing work. Reuse the simplest solution that meets the
  request. Ask if an ambiguity would change the result. Report unrelated findings
  separately and leave them untouched.

Challenge assumptions with the smallest check that distinguishes likely causes.
Use [targeted TDD](../../../AGENTS.md#standalone-build) and verify affected behaviour.

## Track and verify the full request

Follow the [completion rules](../../../AGENTS.md#verify-the-full-request) throughout the task.

1. Keep one checklist row per requested outcome and per promise. Record what the
   owner must be able to do or see, where, and what would prove it. Update the row
   when the owner clarifies it. Carry open items across releases and handoffs.
2. Resolve ambiguity with the owner before changing scope. Ask before dropping,
   deferring or replacing a requirement.
3. Exercise the user's actual workflow. For an editor change, open the relevant
   board, make the change on a test copy, save, reopen and verify its effect.
4. For affected installations, test an upgrade from the previous version with
   existing boards and compare customizations, settings, cards and history before
   and after. Distinguish a fresh install, a tested upgrade and a verified deployment.
   Check the running target when deployment is requested and authorized.
5. Before reporting readiness, check the original requests and your promises
   against the actual delivery, including the owner's screenshots. Try a case
   where a partial implementation would pass the existing tests. For example,
   distinguish adding a new harness from re-enabling a built-in one. For model
   choices, check two versions of the same family. Trace the visible label to
   the selectable ID and what the runner receives. An alias or a past run alone
   cannot establish which version will run.
6. In the final report, mark each requirement **Verified** with evidence,
   **Remaining** with the missing work, or **Blocked** with the specific blocker.
   Correct any earlier overstatement explicitly. Keep deferred work separate
   from the approved scope and identify it in the handoff.
7. Continue any authorized work that can proceed. Only call the request complete
   when every agreed outcome is verified.

## Restore the owner's environment

1. Prefer an isolated test copy and one-time overrides. Before changing the real
   setup, record the saved target mode, URL, port, image, volume, runner state
   and any settings you will change. Keep credentials out of the record.
2. Arrange cleanup before testing. Always undo temporary changes on success,
   failure or interruption unless the owner explicitly asks to keep them.
   On resuming interrupted work, check for pending cleanup first. Preserve
   concurrent owner edits, active jobs and persistent data.
3. If the owner used managed Local, use the installed CLI to restore it with
   `kugg dashboard local --no-open` on the original port. An explicit loopback
   URL skips image management. Preserve any originally configured URL instead
   when that was the owner's choice. Return services to their prior running state.
4. Verify the saved settings and the owner's normal command without a target
   override. For a running Local setup, check `kugg dashboard --no-open`,
   `kugg status`, the release image matching the installed CLI, the original
   data volume and the runner. If cleanup is blocked, tell the owner immediately
   what remains changed and why. Keep the task open until verified.

## UI and UX

For each proposed element, name the task it supports and verify that task in
the preview. If removing it would cost the user no action, decision or useful
information, leave it out. Verify that every apparent control works and every
selection represents a real choice. Keep model choices where users select a
model. Do not duplicate the catalog on the Harnesses management page.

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
