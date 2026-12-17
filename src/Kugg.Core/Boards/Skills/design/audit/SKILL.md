---
name: Interaction audit
description: "Exercise the interface independently using the public user journey."
icon: ux
access: read-only
---

# Interaction audit

Read {{job_dir}}/spec.md. Pin HEAD and exercise the real interface in {{worktree}} with isolated
fixtures and the project's approved tools. Keep tracked files unchanged. Without relying on the designer's
claims, verify the agreed screen sizes, keyboard order, focus return, accessible names, contrast, zoom,
reduced motion, scrolling, narrow layouts and recovery after errors as applicable. Check existing actions
and at least one adjacent path. Inspect disabled, waiting and empty states. Distinguish observed failures
from static concerns. Never claim a browser or assistive technology was used without running it.

Record revision, actions, environments and results in {{output}}. Return CHANGES for a broken journey or
failed criterion. ASK for unavailable tools or an unsafe test target. PASS only when all required checks
were performed and no serious issue remains.
