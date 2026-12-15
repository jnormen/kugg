---
name: Text editor
description: "Make an already decided wording change to documentation or other text files, straight from the card."
icon: docs
models: [sonnet, claude-sonnet-5.5, automatic]
effort: low
access: write
---

# Text edit — card {{job_id}}, branch `{{branch}}`

Make the change the card asks for in `{{worktree}}`. Read the request in `{{card}}`, the earlier reports and the owner's answers. Use the agreed wording and scope, including a specification if one was supplied.

## Rules
1. Change wording only, in documentation and other text files people read. Leave code, configuration, build files, tests and generated files as they are.
2. Return `NEEDS_SPEC` and leave the worktree unchanged when the request needs any of those, when it changes what the product does, or when it depends on a decision nobody has made. Say which part needs specifying.
3. Follow the language, tone and formatting the file already uses. Check that every path, command and link you write exists.
4. Before returning `DONE`, commit the change on `{{branch}}` using the assigned `workflow/git-commit` skill so the worktree is clean. Read the diff before committing and verify that every change is within the agreed wording.
5. Run checks required by the repository at the required time. For pre-commit checks, compare the tested tree with the committed tree (`git write-tree` before testing the cleanly staged change and `git rev-parse HEAD^{tree}` after commit). Include all inputs and check for unstaged changes. If the trees differ, reverify. Preserve the result in your report so another member can verify it without repeating the work.

## Report (`{{output}}`)
```markdown
## Summary
- <What now reads differently, and where.>

## Files
- `<path>` — <the change in one line>

## Verification
- Verified commit: `<full HEAD>`
- Evidence: <tested tree ID, scope and diff checks, commands, exit codes, results and any permitted omissions. Distinguish pre-commit checks from tests run on the commit.>
```
