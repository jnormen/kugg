# Publish the change for review

This skill packages the change and its evidence into a pull request, a proposal to merge one branch into another. The selected runner controls reasoning settings.

## What it uses

The request or specification, branch commits and diff, relevant reports, target branch and repository remote.

## How it works

```text
Check the assigned branch and compare committed files with the target
├─ No checkout or uncommitted changes → ask for the missing prerequisite
├─ No file change → check for earlier delivery and avoid an empty PR
└─ Changed files → summarize the change and evidence
             ↓
Write the pull request description
├─ Prior publication → verify the same open PR and exact head, then update its description
├─ Changed identity, lost remote or uncertain result → ASK
├─ First hosted publication → verify the published head and branch pair before creating the PR
└─ No remote → ask about hosting unless local delivery was agreed
```

## Example

After a correction to PR 42, update PR 42 and carry forward the review request IDs. Ask the owner about a closed PR before publishing anything else. A reviewer receives a URL, a summary and the tested revision. Publishing the proposal does not by itself approve or merge it.

## Technical detail

The read-only proposal.py helper checks the assigned branch and compares committed trees with the merge base and fetched target. It never publishes or reads another project. `pushes: true` in the skill's header asks Kugg to push. For hosted work Kugg stops secret files and files the repository's `.gitignore` names, and pushes the branch before this skill runs. Earlier steps stay on the computer that did them. A job in several repositories gets one PR in each repository it changed. Verify both live branch tips before updating the PR. Compare the remote branch tip with the local commit. Ask if it is missing or different. Never push or accept a provider prompt to push. Set `retainBranch: true` on the step that creates the PR. This keeps the remote branch available even if work stops before a report is saved. Check the hosting provider before removing a retained branch.

Writes `pr.md` and reports the verified repository, PR identity, branches, full commit and pending review obligations. Uses the hosting provider for GitHub or Azure DevOps when configured. Missing checks or review are disclosed.

For a wording change, cite the matching verification report and run any fresh checks the repository requires before push. Record the command and result for the published revision. A new hosted PR alone creates no requirement for human review. Carry forward any actual policy or correction that requires it.

A confirmed creation counts once. An existing PR is linked. Both carry the original provider opening time when available. Use the canonical hosted PR URL. Local runs emit no PR metrics.
