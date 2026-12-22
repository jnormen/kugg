# Does this request belong here?

Intake gives the owner an early answer about whether the request fits the project and whether someone can start from the information supplied.

## What it uses

The original request, project scope, existing code and any verification instructions supplied by the owner.

The assignment uses the card’s starting model unless the board specifies a model. With no selection the runner uses its default.

Intake keeps a type supplied by the owner. For an untyped card, the runner can offer a
`kugg_decide(card-type)` question with the IDs and descriptions from the saved board.
The same model selects an ID while reading the request. The runner validates that choice
locally. There is no second model call or confidence score.

A broken promise suggests a bug, a measured technical problem an issue, a new user outcome a story and planned technical work a task. Board definitions govern. A service endpoint alone needs no screen. Intake asks about conflicting labels or mixed goals before routing.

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

“Export used to work, but now it produces an empty file” fits `bug` on a board that
offers `bug` and `task`. For “Change export”, ask what the owner expected and what
happened. Leave the type open until the answer distinguishes the options.

A request to double a retry delay aims to prevent duplicate payments. A delayed retry can still charge twice. Record the need and the example, retain any required timing constraint and ask only about unresolved policy.

Suppose the project excludes “sending invoices”. A request to send invoices gets a rejection quoting those words. A request to preview an invoice email could prompt this question for the owner: “Does ‘sending invoices’ also exclude a preview that sends nothing?”

## Technical detail

The primary skill declares `kugg_decide(card-type)` in `tools`. When the runner offers
the question, write one ID to `{{output}}.type`. For `ASK`, leave that file out and put
the question in the report. Choose the outcome from the board's routes independently.

For example, the Enterprise dispatcher routes a defect through BUG and a planned task through TASK. A standalone intake can accept work with ACCEPT. The board supplies the available choices.

For direct build, the team must have authority to make the change and a way to verify every requirement. A bug also needs a trigger and an observed failure. Intake copies that information to `spec.md`. Security, persistent data contracts, external APIs, changes across systems and unresolved design choices need specification.
