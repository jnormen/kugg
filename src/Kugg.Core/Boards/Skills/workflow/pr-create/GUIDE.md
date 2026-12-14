# Publish the change for review

This skill packages the change and its evidence into a pull request, a proposal to merge one branch into another.

## What it uses

The request or specification, branch commits and diff, relevant reports, target branch and repository remote.

## How it works

```text
Summarize the change and evidence
             ↓
Write the pull request description
├─ Hosted repository → push branch → create or update PR
└─ No remote → record branch ready for local merge
```

## Example

A reviewer receives a URL, a summary and the tested revision. Publishing the proposal does not by itself approve or merge it.

## Technical detail

Writes `pr.md` and reports the branch and commit. Uses the hosting provider for GitHub or Azure DevOps when configured. Missing checks or review are disclosed.
