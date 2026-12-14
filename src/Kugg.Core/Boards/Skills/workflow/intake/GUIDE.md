# Does this request belong here?

Intake gives the owner an early answer about whether the request fits the project and whether someone can start from the information supplied.

## What it uses

The original request, project scope, existing code and any verification instructions supplied by the owner.

## How it works

```text
Read the request and compare it with scope
├─ Request explicitly excluded → REJECT and quote the rule
├─ Wrong project or already exists → REJECT and explain why
├─ Exclusion might apply → ASK the owner and quote the rule
├─ Essential rule missing → ASK one question with concrete options
├─ Small, reversible and fully specified → DIRECT_BUILD if offered
└─ Other in-scope work clear enough to specify → ACCEPT
```

## Example

Suppose the project excludes “sending invoices”. A request to send invoices gets a rejection quoting those words. A request to preview an invoice email could prompt this question for the owner: “Does ‘sending invoices’ also exclude a preview that sends nothing?”

## Technical detail

For direct build, the team must have authority to make the change and a way to verify every requirement. A bug also needs a trigger and an observed failure. Intake copies that information to `spec.md`. Security, persistent data contracts, external APIs, changes across systems and unresolved design choices need specification.
