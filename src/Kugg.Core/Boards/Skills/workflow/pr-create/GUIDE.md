# Publish the change for review

This skill packages the change and its evidence into a pull request, a proposal to merge one branch into another. The selected runner controls reasoning settings.

## What it uses

The request or specification, branch commits and diff, relevant reports, target branch and repository remote.

## How it works

```text
Summarize the change and evidence
             ↓
Write the pull request description
├─ Prior publication → verify the open PR and update the same branch
├─ Changed identity, lost remote or uncertain result → ASK
├─ First hosted publication → check branch pair, push and confirm PR
└─ No remote → record branch ready for local merge
```

## Example

After a correction to PR 42, update PR 42 and carry forward the review request IDs. Ask the owner about a closed PR before publishing anything else. A reviewer receives a URL, a summary and the tested revision. Publishing the proposal does not by itself approve or merge it.

## Technical detail

When assigning this skill, set `retainBranch: true` on the step that publishes the branch. This keeps the remote branch available even if work stops before a report is saved. Check the hosting provider before removing a retained branch.

Writes `pr.md` and reports the verified repository, PR identity, branches, full commit and pending review obligations. Uses the hosting provider for GitHub or Azure DevOps when configured. Missing checks or review are disclosed.

For a wording change, cite the matching verification report and run any fresh checks the repository requires before push. Record the command and result for the published revision. A new hosted PR alone creates no requirement for human review. Carry forward any actual policy or correction that requires it.

A confirmed creation counts once. An existing PR is linked. Both carry the original provider opening time when available. Use the canonical hosted PR URL. Local runs emit no PR metrics.
