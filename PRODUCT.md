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

## Capabilities and Constraints

- Workspace connections identify external projects. Issue triggers currently support manual preview. Linking a trigger does not activate polling.
- A receiving column selects its incoming sources. The board defines the steps and routes. The dashboard must work with renamed columns, custom instructions and workflows unrelated to the shipped examples.
- Board edits are drafts until published. Saving a standalone workspace resource can affect multiple boards immediately.
- See the [handbook](docs/workspace.md) for user workflows and [architecture](docs/architecture.md) for runtime boundaries.

## Brand Commitments

Use the Kugg name and [mark](src/Kugg.Dashboard/kugg-mark.svg). Dashboard copy is in English. Use the user's board and step names verbatim.

## Evidence on Hand

The built-in demo and [browser tests](tests/Kugg.Browser.Tests) supply example tasks, waiting states, empty workspaces and mobile layouts. They are fixtures. They do not measure user satisfaction.

## Product Principles

1. Show what needs a decision and keep the path back to the full board.
2. Make scope, destination and consequences visible before committing an action.
3. Preserve the user's place, filter and input across interruptions wherever possible.
4. Keep preview, draft, publication and execution distinct.
