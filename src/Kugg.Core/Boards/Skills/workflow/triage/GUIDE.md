# What kind of work is this?

Triage checks that the label on a request matches the problem described. The classification helps people distinguish a broken promise from a request for something new.

## What it uses

Read the assigned card type, request, latest intake evidence and any owner clarification. Revisit earlier reports when evidence conflicts or is missing. A clear classification needs no second repository survey.

## How it works

```text
Does the request support its assigned type?
├─ Type conflicts, goals are mixed or behaviour is unclear
│  └─ ASK the owner one specific question
└─ Yes → report the assigned type and the decisive evidence
   └─ A more specific outcome is offered and fully matches → use it
```

## Example

A promised download that produces an empty file is a bug. A request to offer downloads for the first time is a story. A card labelled “task” that describes the first case prompts a question.

For planned changes, identify the requested surface. Adding an MCP tool or REST endpoint in a web project is service work. Designing a search screen and its endpoint is a visual journey. For “improve search”, ask whether the owner means the screen, the service or both. Use the answer before choosing a route.

## Technical detail

A bug breaks existing behaviour, an issue describes a current technical problem with evidence, a story asks for a new user outcome and a task describes planned technical work. If the owner needs to change the type, the response explains which prefix to use when resubmitting. A more specific outcome preserves the assigned type.
