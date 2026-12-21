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
Stop once the requested result is verified.

For dashboard work, use Impeccable and [DESIGN.md](../../../DESIGN.md). Preserve
Kugg's visual language and interaction patterns.

For planned work, update the [handoff](../../../docs/spec-delad-server.html#nasta-session)
with progress and remaining checks. For verified user-visible changes, add or update
one short English [release note](../../../docs/release-notes.txt) with `[new]`,
`[improved]` or `[fixed]`. Report what changed, what passed and any gaps.
