# Can the card safely include the latest target?

After a verified conflict the agent updates the card branch in its own worktree. It needs the original request, current source and target commits, repository rules and any existing PR identity.

## How it works

```text
Verify the clean branch, source, destination and policy
├─ Identity, intent or permission uncertain → ASK
├─ Target already included → verify the existing result
└─ Combine both commits on the card branch
   ├─ Competing requirements or failed checks → abort this merge and ASK
   └─ Compatible edits → preserve both, test, recheck and commit
Verified clean result → RESOLVED with both inputs, revision and checks
```

## Example

Two cards add different entries at the same position in a list of supported formats. Keep both when ordering has no meaning and test both entries. If two cards change the same spending limit to different amounts, leave the original branch intact and ask which rule applies.

## Technical detail

The agent never writes to the target or sends a push. A new commit needs fresh verification and approval. The report identifies the input revisions, affected files, checks and any cleanup needed.
