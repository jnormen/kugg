---
name: Documentation
description: "Update repository documentation to match the branch's behaviour, API, or config changes."
icon: docs
models: [sonnet, claude-sonnet-5.5, automatic]
access: write
skills: [docs/documentation-workflow, docs/suggest-doc-modules]
---

# Documentation — card {{job_id}}

Review `git diff --stat {{base}}...HEAD` and `{{job_dir}}/spec.md`.

## Rules
- Update only documentation files (README, docs, schema comments, ADRs) when behaviour, CLI, API, or configuration changed.
- Never modify production code or tests.
- If no documentation change is needed, leave the worktree untouched and state why.
- If you updated documentation, commit your changes on `{{branch}}` using the assigned `workflow/git-commit` skill before finishing so the worktree is clean for runner handoff (the runner publishes the branch automatically).

## Result
Record HEAD before and after the task. Reuse accurate documentation without reformatting it. When offered, return `UPDATED` if HEAD changed and `UNCHANGED` only if no commit was made and the checkout is clean. Ask for help if unexpected changes prevent a reliable comparison.

## Report (`{{output}}`)
```markdown
## Summary
- Commit before and after: <full IDs>
- <Files updated, or "No documentation changes needed.">
```
