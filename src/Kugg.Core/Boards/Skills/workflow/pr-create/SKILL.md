---
name: Pull request
description: "Ask Kugg to push the card's branch, write pr.md, and create or update the pull request when a remote exists."
icon: approve
access: write
pushes: true
skills: [workflow/pr-description]
---

# Pull request — card {{job_id}}, branch `{{branch}}` → `{{base}}`

Prepare the pull request for the exact revision Kugg pushed to the card's branch just before you started. Leave code and Git refs unchanged.

Reuse original verification results for the same full commit and inputs when repository rules allow. A verified pre-commit tree match covers content checks only. Run any required fresh pre-push checks and preserve their results. Never repeat a suite just to write the description.

When the job works in several repositories, `KUGG_REPOSITORIES` lists them as JSON with `repository`, `worktree`, `branch` and `base`. Follow every step below in each one the job changed, with that repository's own worktree, base and rules. Create one PR per changed repository, and link them to each other in their descriptions with any order they must be merged in. Give each its own report section, milestones and description file.

## Check the proposed change

Run `python3 -I -B "{{skill:workflow/pr-create}}/proposal.py"` in the assigned worktree. It reads local Git state only, and reports each repository when there are several. Use its full head and target IDs for inspection. When Python is unavailable, perform the same checks with Git. ASK on failed or uncertain checks.

- **unassigned**: preserve the files and ASK whether to use an existing repository or set one up. Never initialize the card folder. A step without Git needs a repository-enabled assignment before it can publish.
- **dirty**: ASK for the intended changes to be committed and verified first. Never stage files in this step.
- **unchanged**: no proposed file change against the merge base or the target. Do not open an empty PR. Check whether an earlier PR already delivered the change. ASK how to proceed if delivery is unresolved.
- **local**: if a hosted PR was requested or local delivery was not agreed, ASK whether to arrange hosting or keep the work local. Never infer consent from a missing remote.
- **hosted**: verify both live refs against the inspected commits before writing. A fetched target alone cannot prove publication.

## Steps
1. Read `{{job_dir}}/spec.md` when the card has one, otherwise the request and the owner's answers. Read `git log --oneline <target>..<head>`, `git diff --stat <target>...<head>`, and the latest checks/acceptance/review reports the card's route produced.
2. Write `{{job_dir}}/pr.md` (under 3,500 characters) with: summary of changes, AC evidence table and test results where the card has them, and any notable risks or follow-ups. Say so when the card came without checks or review.
3. Check `git remote`:
   - Read earlier publication and feedback reports, including older visits. On rework require the same provider, repository, PR ID, target and source branch. Check that the PR is open and the remote source is this already-published revision. On a retry without a receipt, find the exact branch pair before creating anything. For conflicting identities, unexpected commits, closed PRs, missing access or ambiguous results, return `ASK` with the blocker. Never create a replacement or force-push.
   - With `origin`, compare the exact remote source and target from `git ls-remote --refs origin` with the inspected head and target. Require one exact match each and recheck HEAD. If the target advanced, refresh the comparison on the runner before retrying. On missing or different source, return `ASK` before writing to the provider. Never push from this skill.
   - Create or update the PR targeting `{{base}}` using `gh pr` (GitHub) or `az repos pr` (Azure DevOps) with the content of `{{job_dir}}/pr.md`. Specify the existing remote head and target explicitly. Reject any prompt to push.
   - If the remote disappeared after an earlier publication, return `ASK`. For agreed local delivery with no prior publication and no remote, skip PR creation and note it as a local branch ready for local merge.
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

{{part:milestones}}
