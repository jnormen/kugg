---
name: Git commit
description: "Verify the worktree changes and commit them cleanly on the card branch."
icon: build
access: write
---

# Git commit — card {{job_id}}, branch `{{branch}}`

Commit all intended changes in `{{worktree}}` onto branch `{{branch}}`.

## Steps
1. Without an assigned repository, preserve the files and return ASK for a destination or approved setup. Never initialize Git in a card folder.
2. Verify the assigned tree and exact branch. Inspect `git status --short --untracked-files=all`, `git diff` and `git diff --cached`. If clean, report "Nothing to commit." and finish.
3. Match changes to this card. ASK about unrelated staged files, mixed changes in one file, secrets, generated output or uncertain ownership. Leave unrelated files untouched.
4. Stage only reviewed paths with `git add -- <paths>`. Check the full staged diff again, including deletions. Use a clear message such as `kugg({{job_id}}): <short summary>`. Never push here.
5. Verify the commit with `git show --stat HEAD`, check the working tree and record the full SHA. Report any remaining changes.

## Report (`{{output}}`)
```markdown
## Commit
- Branch: `{{branch}}`
- Commit: `<sha>` (or "Nothing to commit")
- Files: <count / short summary>
```
