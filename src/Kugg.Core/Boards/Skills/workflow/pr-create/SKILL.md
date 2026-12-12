---
name: Pull request
description: "Write pr.md, push the card branch, and create or update the pull request when a remote exists."
icon: approve
models: [sonnet, claude-sonnet-5.5, automatic]
effort: low
access: write
skills: [workflow/pr-description]
---

# Pull request — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Prepare the pull request description and publish the branch.

## Steps
1. Read `{{job_dir}}/spec.md` when the card has one, otherwise the request and the owner's answers. Read `git log {{base}}..HEAD --oneline`, `git diff --stat {{base}}...HEAD`, and the latest checks/acceptance/review reports the card's route produced.
2. Write `{{job_dir}}/pr.md` (under 3,500 characters) with: summary of changes, AC evidence table and test results where the card has them, and any notable risks or follow-ups. Say so when the card came without checks or review.
3. Check `git remote`:
   - If `origin` exists: push `{{branch}}` (`git push -u origin {{branch}}`).
   - Create or update the PR targeting `{{base}}` using `gh pr` (GitHub) or `az repos pr` (Azure DevOps) with the content of `{{job_dir}}/pr.md`.
   - If no `origin` remote exists (local repository), skip pushing/PR creation and note it as a local branch ready for local merge.
4. Record the commit SHA (`git rev-parse HEAD`) and PR URL (if created) in your report.

## Report (`{{output}}`)
```markdown
## Pull request
- Branch: `{{branch}}` → `{{base}}`
- Commit: `<sha>`
- PR: `<url or "Local repository (no remote)">`
- Description: `{{job_dir}}/pr.md`
```
