# Update the instructions people actually use

This skill brings the project’s documentation into line with a delivered change. It considers what readers will do differently.

## What it uses

The agreed behaviour, the branch changes and existing documentation such as quick starts, examples or reference pages.

## How it works

```text
Compare behaviour before and after
├─ Reader instructions still accurate and HEAD unchanged → UNCHANGED
└─ Reader action changed → update relevant pages
                           ↓
                      commit documentation → UPDATED
Unexpected checkout changes → ask for help
```

## Example

If a command now requires a workspace name, update the first-run example where users copy it. A new commit needs fresh evidence. An internal rename with no effect on a reader can leave the guide as it stands.

## Technical detail

May edit documentation, schema comments and decision records. Its report compares the full commit IDs before and after the task and names updated files or gives the reason no documentation change was needed.
