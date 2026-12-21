# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

Product owners describe work, check where it will go and answer questions. Developers run cards in an agent CLI, investigate changes and review outcomes. Factory authors configure boards and reuse workspace resources. These roles can overlap.

## Product Purpose

Kugg runs user-defined software factories. A team should be able to follow a card from the original request to the current step, understand why work paused and decide what happens next.

## Operating Context

Jobs is the cross-board queue for one workspace. Boards shows how work moves. A card created in Jobs waits for an agent CLI to take over. An agent can also create a card through MCP. A discovery board can work without a repository.

## Continuity across computers

A card belongs to its workspace on the selected server. Closing an agent chat can leave the personal runner working. The dashboard should tell the owner which machine has the step, when it last reported and what can be recovered elsewhere. After interruption the owner can select a matching computer for a retry. The server preserves accepted results and the shared Git remote carries published code.

**Resume in CLI** offers a one-attempt retry on the computer running the command. The runner returns its result to that same card and normal routing continues. An explicit local editing session with a verified return to the factory is a future extension.

Future delegation to a teammate requires authenticated identities, explicit permissions and an audit history. For one owner, paired personal runners can already recover the last encrypted draft on the same server. Display its time and any skipped save. Preserve Git history and use a verified source. Newer edits can remain local. A shared copy should let the owner preview a summary and optionally include selected unpublished changes while the source computer is online. Keep private history separate. Never imply that a chat session or a laptop’s working directory moved with the card.

## Capabilities and Constraints

- Workspace connections identify external projects. Issue triggers currently support manual preview. Linking a trigger does not activate polling.
- A receiving column selects its incoming sources. The board defines the steps and routes. The dashboard must work with renamed columns, custom instructions and workflows unrelated to the shipped examples.
- Board edits are drafts until published. Saving a standalone workspace resource can affect multiple boards immediately.
- See the [handbook](docs/workspace.md) for user workflows and [architecture](docs/architecture.md) for runtime boundaries.

## Brand Commitments

Use the Kugg name and [mark](src/Kugg.Dashboard/Infrastructure/Web/kugg-mark.svg). Dashboard copy is in English. Use the user's board and step names verbatim.

## Evidence on Hand

The built-in demo and [browser tests](tests/Kugg.Browser.Tests) supply example tasks, waiting states, empty workspaces and mobile layouts. They are fixtures. They do not measure user satisfaction.

## Product Principles

1. Show what needs a decision and keep the path back to the full board.
2. Make scope, destination and consequences visible before committing an action.
3. Preserve the user's place, filter and input across interruptions wherever possible.
4. Keep preview, draft, publication and execution distinct.
