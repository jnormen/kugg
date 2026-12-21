# Save an identifiable revision

A commit records the intended changes together so another person or worker can identify precisely what was saved. The selected runner controls reasoning settings.

## What it uses

The files and differences in the card’s working copy, including staged and untracked files.

## How it works

```text
Inspect what changed
├─ Nothing intended → report nothing to commit
└─ Intended changes → exclude stray or sensitive files
                       ↓
                 commit → verify clean state → report ID
```

## Example

If the change includes a receipt template and a temporary debug log, the commit should contain the template and its intended tests. The report identifies the saved revision.

## Technical detail

Checks staged, unstaged and new files in the assigned repository. Stages only reviewed paths and records the full commit ID. Unexpected staged files or missing Git require a decision. Original drafts stay in the card folder. Publishing a branch and merging it are separate operations.
