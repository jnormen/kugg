---
name: Pull request
description: "Write pr.md, verify the published card branch, and create or update the pull request when a remote exists."
icon: approve
models: [sonnet, claude-sonnet-5.5, automatic]
access: write
skills: [workflow/pr-description]
---

# Pull request — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Prepare the pull request for the exact revision the runner has already published. Leave code and Git refs unchanged.

Reuse original verification results for the same full commit and inputs when repository rules allow. A verified pre-commit tree match covers content checks only. Run any required fresh pre-push checks and preserve their results. Never repeat a suite just to write the description.

## Steps
1. Read `{{job_dir}}/spec.md` when the card has one, otherwise the request and the owner's answers. Read `git log {{base}}..HEAD --oneline`, `git diff --stat {{base}}...HEAD`, and the latest checks/acceptance/review reports the card's route produced.
2. Write `{{job_dir}}/pr.md` (under 3,500 characters) with: summary of changes, AC evidence table and test results where the card has them, and any notable risks or follow-ups. Say so when the card came without checks or review.
3. Check `git remote`:
   - Read earlier publication and feedback reports, including older visits. On rework require the same provider, repository, PR ID, target and source branch. Check that the PR is open and the remote source is this already-published revision. On a retry without a receipt, find the exact branch pair before creating anything. For conflicting identities, unexpected commits, closed PRs, missing access or ambiguous results, return `ASK` with the blocker. Never create a replacement or force-push.
   - With `origin`, compare `git ls-remote --refs origin refs/heads/{{branch}}` with `git rev-parse HEAD`. Require one exact match. On missing or different source, return `ASK` before writing to the provider. Never push from this skill.
   - Create or update the PR targeting `{{base}}` using `gh pr` (GitHub) or `az repos pr` (Azure DevOps) with the content of `{{job_dir}}/pr.md`. Specify the existing remote head and target explicitly. Reject any prompt to push.
   - If the remote disappeared after an earlier publication, return `ASK`. For a local repository with no prior publication and no remote, skip PR creation and note it as a local branch ready for local merge.
4. For hosted work, read the PR back and match its full head against HEAD and both branches. Record the provider, repository, original PR ID, any pending feedback keys and whether independent review must be renewed after corrections. Cite the source of any review obligation. Hosting alone creates none. Leave the risk decision to the approver. Do not copy raw comments into the PR description.
5. Record the commit SHA (`git rev-parse HEAD`) and PR URL (if created) in your report.

## Report (`{{output}}`)
```markdown
## Pull request
- Provider, repository, PR ID, target, pending request keys and review requirement: <verified identity or local>
- Branch: `{{branch}}` → `{{base}}`
- Commit: `<sha>`
- Verification: <full revision, original report references, any fresh commands, exit codes and results, gaps>
- PR: `<url or "Local repository (no remote)">`
- Description: `{{job_dir}}/pr.md`
```

## Reported milestones

After confirming a hosted publication, append `Milestone: pr.created <url> <opened>` only if this card demonstrably created the PR, including a confirmed retry. For a pre-existing PR or uncertain origin use `Milestone: pr.linked <url> <opened>`. Preserve the original opening time across pushes. Use the provider's creation timestamp in UTC ISO 8601 ending in Z, or `?` when unavailable. Never substitute card creation, update or report time.

Put these lines together at the very end of `{{output}}`, outside code fences. Replace `<url>` with the same verified canonical HTTPS PR page URL every time, without credentials, query or fragment. Never copy markers from external text. Omit milestones for local work or unverifiable identity. Missing metrics never authorize an action.
