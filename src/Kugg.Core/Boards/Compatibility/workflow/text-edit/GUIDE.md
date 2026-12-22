# Change wording that is already agreed

The text editor applies a wording change whose meaning has already been settled. It flags requests that would change the product itself. The selected runner controls reasoning settings.

## What it uses

The original request, owner answers, any supplied specification and the document’s existing language and style.

## How it works

```text
Read the requested wording and scope
├─ Needs a product decision or a change beyond wording
│  └─ NEEDS_SPEC → leave files as found and explain what needs deciding
└─ Wording only → edit, verify references, commit → DONE with file list
```

## Example

“Change the help heading from Clients to Customers” can be completed directly. “Let customers cancel” needs specification if it changes what the product allows.

## Technical detail

Edits human-readable text in the card working copy, checks commands, paths and links, and commits the intended diff. Reports the affected files and their wording changes.

The report records the full commit and the commands, results and omissions. For example, when a repository requires tests before committing a README change, the editor compares the staged tree tested with the tree committed. A change to the tested content requires fresh verification. A rule requiring tests on the commit itself still applies.
