# Where should a reader look for this answer?

This skill proposes the smallest documentation change that puts an answer where its audience will look.

## What it uses

A reader’s question, the change that prompted it and existing documentation.

## How it works

```text
What is the reader trying to do?
├─ Start using it → quick start
├─ Look up options → reference
├─ Recover from failure → troubleshooting
└─ Understand a lasting trade-off → decision record
```

## Example

If users cannot recover from an expired connection, a short troubleshooting entry can point to the existing settings reference instead of repeating every option.

## Technical detail

Returns proposed audience, file and stale claim. A new page is suggested only when the question has no suitable existing home.
