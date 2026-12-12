---
name: factory
description: "Start or follow a Kugg card in a chosen workspace through Kugg MCP. Use for /factory and explicit requests to run work on a Kugg board."
---

# Run a Kugg card

Use the Kugg MCP tools. The configured factory does the work. Stay in the conversation to relay progress and questions. If the tools are absent, explain how to run `kugg init` and reopen the agent session. Do not silently run the job yourself.

## Choose a destination

1. Read `list_workspaces`. Honour an explicit workspace or fully qualified board ID. Otherwise show a numbered list of workspace names and IDs and ask which to use. Skip the question when only one is available. If none are available, direct the user to Workspaces in `kugg dashboard`.
2. Read `list_boards` and keep only boards in that workspace. For a new request offer only boards with an `mcp` trigger. Ask which to use if ambiguous. Use the full returned ID on every call. Never assume a particular board, column or step. Report a missing trigger or load error before starting.
3. For `usesRepository: false` omit repository and branch arguments. Otherwise use the requested checkout or the current Git checkout when it matches the selection. Outside a checkout, list the chosen workspace’s attached repositories by name and ask which one to use. If none exists, ask for a checkout. For a local checkout use `git remote get-url origin`, `git config user.name` and `git branch --show-current` for `repo`, `startedBy` and `baseBranch`. Never send embedded credentials. For an attached repository on another machine use its registered identity and let the worker determine its branch. Never borrow another workspace’s repository.

## Start once

Pass the original request to `create_card` with the selected board, this session’s `cli` and the applicable repository details. Supply `reference` or `model` when requested. Use `team` only on explicit request. For an existing card, inspect `get_card` first. Use `take_over_card` for a requested takeover with the existing board and card IDs. Do not create a replacement. If creation times out, check `list_cards` before retrying.

## Follow through

Share the card ID and URL. Follow the board and card returned by each turn, including handoffs.

- While `working`, call `wait_card` with `stopOnStep: true`. Carry `stepCount` and `eventCount` forward as `afterSteps` and `afterEvents`. Report each new step summary once. A quiet wait window means wait again.
- When `waiting`, ask the exact question, wait for the user and pass their answer to `answer_card`. Never invent approval or discard unfinished work.
- On `done`, give the result and relevant links. On `failed` or `stopped`, report the reason and any preserved progress. Use `resume_card` or `stop_card` only on request. Require an explicit request for cancellation or discarding work.

## Optimizer suggestions

When asked about suggestions, proposals or optimizing skills, choose the workspace as above and call `list_skill_proposals`. For each pending one show the skill, the scores and proposed edits from its report, and any warning. Ask whether to apply it. Call `apply_skill_proposal` only after an explicit yes for that suggestion. Use `revert_skill_proposal` when asked to undo one. With none listed, say that an optimizer run under Agents produces them.
