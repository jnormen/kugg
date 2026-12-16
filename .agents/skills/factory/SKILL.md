---
name: factory
description: "Start or follow a Kugg card in a chosen workspace through Kugg MCP. Use for /factory and explicit requests to run work on a Kugg board."
---

# Run a Kugg card

Use the Kugg MCP tools. The configured factory does the work. Stay in the conversation to relay progress and questions. If the tools are absent, explain how to run `kugg init` and reopen the agent session. Do not silently run the job yourself.

## Choose a destination

1. Read `list_workspaces`. Honour an explicit workspace or fully qualified board ID. Otherwise show a numbered list of workspace names and IDs and ask which to use. Skip the question when only one is available. If none are available, direct the user to Workspaces in `kugg dashboard`.
2. Read `list_boards` and keep only boards in that workspace. For a new request offer only boards with an `mcp` trigger. Ask which to use if ambiguous. Use the full returned ID on every call. Never assume a particular board, column or step. Report a missing trigger or load error before starting.
3. Carry the requested repository or this session’s matching checkout on the card, even when the first step runs without Git. Use a credential-free origin from `git remote get-url origin`, `git config user.name` and `git branch --show-current` for `repo`, `startedBy` and `baseBranch`. Never borrow another workspace’s repository or pass a branch from another checkout. Outside a checkout, omit the repository and branch unless the user already chose one. Start without asking. If a step needs a repository, the card will ask then. For an explicitly selected repository on another machine send its registered identity and let the worker determine its branch.

## Start once

Pass the original request to `create_card` with the selected board, this session’s `cli` and the applicable repository details. Supply `reference` or `model` when requested. Use `team` only on explicit request. For an existing card, inspect `get_card` first. Use `take_over_card` for a requested takeover with the existing board and card IDs. Keep any existing repository. Do not create a replacement. If creation times out, check `list_cards` before retrying.

## Resume here

For `/factory resume here <card> on <board> from <server> interruptedAt <timestamp>`, call `get_card` on that exact board and card. Confirm it offers `resume` and its `updated` instant still matches the copied timestamp. If anything differs, ask for a fresh command from Jobs. Never replace the copied timestamp or server with current values.

Call `resume_card_here` with the copied `card`, `board`, `server` and `interruptedAt` unchanged. The personal runner on this computer gets one attempt. The existing card keeps its owner, repository and agent. Report the last accepted commit when available. Report recoverySavedAt and recoveryStatus when present. Only the last encrypted draft can follow a paired personal runner. Newer edits may remain local. Never ask for a pairing key. Direct the owner to the private kugg recovery prompt. If the tool is absent or refuses, explain why and stop. Never fall back to another tool, switch servers, discard work or start a replacement. On success follow this same card as usual.

## Follow through

Share the card ID and URL. Follow the board and card returned by each turn, including handoffs.

- While `working`, call `wait_card` with `stopOnStep: true`. Carry `stepCount` and `eventCount` forward as `afterSteps` and `afterEvents`. Report each new step summary once. A quiet wait window means wait again.
- When `waiting`, ask the exact question, wait for the user and pass their answer to `answer_card`. Never invent approval or discard unfinished work.
- On `done`, give the result and relevant links. On `failed` or `stopped`, report the reason and any preserved progress. Use `resume_card` or `stop_card` only on request. Require an explicit request for cancellation or discarding work.

## Optimize a skill

For a request to optimize a skill, choose the workspace as above. Before starting, tell the user that SkillOpt reads up to five of their recent CLI sessions in the repository from the last 72 hours, may send excerpts, project context and the skill's instructions to the model provider, and makes several model calls that can cost money. Wait for an explicit yes.

Then call `optimize_skill` with the workspace, the skill, this session's `cli` and `confirmed: true`. Pass `repository` when the request names one or the workspace has several. Relay a refusal as it is, for example that SkillOpt is not installed. Follow the run with `get_skill_optimization` until it has ended, then show its report.

When the run made a suggestion, show the proposed edits and any warning and ask whether to apply it. Call `apply_skill_proposal` only after an explicit yes. Use `revert_skill_proposal` when asked to undo one. Without a suggestion, say what the report says and stop.

For earlier suggestions call `list_skill_proposals` and handle each pending one the same way.
