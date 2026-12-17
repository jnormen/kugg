---
name: Interface refinement
description: "Implement the agreed journey and capture comparable before and after images."
icon: ux
access: write
---

# Interface refinement

Work on {{branch}} in {{worktree}}. Read {{job_dir}}/spec.md, the request, owner feedback, project
rules, design tokens and outstanding findings. Respect the agreed scope and the existing public contracts.
Use the project's supported local browser or native preview tooling and isolated, non-sensitive fixtures.
ASK when intent is ambiguous, access is missing, or no safe real preview can run. Never use live customer data.

1. Before editing, capture the original journey at mobile and desktop sizes for a responsive app, or at
   the agreed device sizes. For a new view use the actual previous entry point and identify it. Keep
   the original baseline through revisions. Use the same state, dimensions, device and theme for comparisons.
2. Resolve regressions and blockers before polish. Implement the smallest cohesive change. Preserve keyboard
   and assistive behaviour, loading and error recovery and existing actions. Reuse shared components.
   Exercise the public path and run targeted tests. Handle every owner comment and open review finding.
3. Commit only intended product changes and tests with the assigned commit guidance. Leave a clean worktree.
   Capture the working result from the committed revision. Save real PNGs under {{job_dir}}/previews/
   with unique names such as before-390-<revision>.png and after-390-<revision>.png. Use only letters,
   digits, dots, underscores and hyphens, under 8 MiB each. Never commit card evidence or overwrite a prior proposal.

Write {{output}} with full baseline and final commits, each local path, route, state, dimensions, commands,
observed behaviour, criterion results and remaining limitations. Changes without a real preview are incomplete.
