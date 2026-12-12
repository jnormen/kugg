---
name: Git commit
description: "Verify the worktree changes and commit them cleanly on the card branch."
icon: build
models: [sonnet, claude-sonnet-5.5, automatic]
effort: low
access: write
---

# Git commit — card {{job_id}}, branch `{{branch}}`

Commit all intended changes in `{{worktree}}` onto branch `{{branch}}`.

## Steps
1. Run `git status --short` and `git diff --stat`.
2. If there are no changes to commit, note "Nothing to commit." and finish.
3. Check that no temporary artifacts, build outputs, `.env` files, or secrets are untracked or staged. Remove stray temp files before committing.
4. Stage intended changes (`git add -A`) and commit with a clear, concise message: `kugg({{job_id}}): <short summary>`.
5. Verify `git status --short` is clean and record the commit SHA (`git rev-parse --short HEAD`).

## Report (`{{output}}`)
```markdown
## Commit
- Branch: `{{branch}}`
- Commit: `<sha>` (or "Nothing to commit")
- Files: <count / short summary>
```
