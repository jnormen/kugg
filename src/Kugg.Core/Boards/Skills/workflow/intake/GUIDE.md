# Does this request belong here?

Intake gives the owner an early answer about whether the request fits the project and whether someone can start from the information supplied.

## What it uses

The original request, project scope, existing code and any verification instructions supplied by the owner.

The assignment uses the card’s starting model unless the board specifies a model. With no selection the runner uses its default.

## How it works

```text
Identify the result and distinguish a suggestion from a requirement
Check whether the suggestion can fail to deliver that result
Compare the need with scope
├─ Request explicitly excluded → REJECT and quote the rule
├─ Wrong project or need already met → REJECT and explain why
├─ Exclusion might apply → ASK the owner and quote the rule
├─ Essential rule missing → ASK one question with concrete options
├─ Small, reversible and fully specified → DIRECT_BUILD if offered
└─ Other in-scope work → matching type or ACCEPT when offered
```

## Example

A request to double a retry delay aims to prevent duplicate payments. A delayed retry can still charge twice. Record the need and the example, retain any required timing constraint and ask only about unresolved policy.

Suppose the project excludes “sending invoices”. A request to send invoices gets a rejection quoting those words. A request to preview an invoice email could prompt this question for the owner: “Does ‘sending invoices’ also exclude a preview that sends nothing?”

## Technical detail

For example, the Enterprise dispatcher routes a defect through BUG and a planned task through TASK. A standalone intake can accept work with ACCEPT. The board supplies the available choices.

For direct build, the team must have authority to make the change and a way to verify every requirement. A bug also needs a trigger and an observed failure. Intake copies that information to `spec.md`. Security, persistent data contracts, external APIs, changes across systems and unresolved design choices need specification.
