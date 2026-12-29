---
name: factory
description: "Start or follow a Kugg card in a chosen workspace through Kugg MCP. Use for /factory and explicit requests to run work on a Kugg board."
---

# Run a Kugg card

Use the Kugg MCP tools. The configured factory does the work. Stay in the conversation to relay progress and questions. If the tools are absent, offer to run `kugg init --cli <name>` for the CLI this session runs in (`claude`, `codex` or `copilot`). Run it only after a yes, then ask the user to reopen the agent session. If `kugg` is not found, explain that it must be on PATH. Do not silently run the job yourself.

## Choose a destination

1. Call `list_workspaces` first. Use the workspace the user named, the one in their full board ID, or the only visible workspace. With several and no explicit choice, show their names and IDs and **wait for the user's choice** even if only one matches the current repository. If none are visible, stop and direct them to Workspaces in `kugg dashboard`. An inaccessible choice is an error.
2. Check `list_boards` within that workspace. Use the requested board even without an `mcp` trigger. If none was named, use the only board or the only board with an `mcp` trigger. Otherwise offer the boards and wait for a choice. Stop on load errors or an unknown destination. Use the full returned board ID on every call.
3. For a new job, omit `step` to start at the first work step. Only when the user requests a specific step, pass its exact ID from the selected board's columns to `create_card`. Ask if unclear. If the tool lacks `step`, stop and request an update. Never retry a rejected step by omitting it. For existing cards first read `get_card` and keep the original workspace and repository. Omit repo and baseBranch on takeover when already bound. For recovery follow Resume here directly.
4. Honour an explicit repository. Otherwise run `kugg checkout` from the user's project directory, even if the MCP bridge started elsewhere. If the command is unavailable, use `git rev-parse --show-toplevel`, a credential-free origin or the Git root when no remote exists, the current branch only if origin has it, and `git config user.name`. Never send credentials. Only when genuinely outside Git with no repository selected, start without repo or baseBranch. Do not initialize Git at intake. Stop on detection errors. Never bypass the factory.

## Check the selected workspace

1. Match the repository by its full normalized identity in that workspace's `list_workspaces` result. A project without a remote uses its absolute Git root. A name alone, a runner advertisement or another workspace's link does not count.
2. If missing, **ask and wait**: “Add <repository identity> to <workspace name> (<id>) before starting this job?” Explain that the link stays until removed. Workspace selection is separate from permission. On no, reject the request before creating a card. On uncertainty, wait. Never register, attach, move a checkout, start, take over or omit a known repository to bypass a refusal. Leave existing cards unchanged.
3. For external runners check `runner_status`. If needed after approval or for an existing link, run `kugg checkout --register` only for this project on the selected server when canRegister is true. For a standalone runner use `kugg-runner register <git-root>` in its configured environment. Check again. Registration only advertises availability.
4. Only after explicit approval for a missing link, call `attach_repository` with that workspace ID, `confirmed: true`, and exactly one of `runnerRepository` (exact advertised identity for external runners) or `path` (Git root on a native server). Never send a runner's folder as a server path. If the server lacks these arguments, stop and request an update. Re-read `list_workspaces` and verify the link before starting. On failure stop and explain the missing permission, checkout or runner. If it requires an administrator, say so and give the repository and workspace the user should ask them to connect.
5. Pass `repo`, `startedBy` and `baseBranch` from the same checkout even for a first step without Git. For a chosen repository elsewhere send its attached identity without a local branch. If a later step asks for a repository, check the selected identity and permission as above before answering on the same card.

## Settle the user's own work

The job always works in its own worktree from the latest version on origin. The user's folder never changes. Read these from `kugg checkout` before creating a card and ask in one message about those that apply. With none of them, do not ask.

- `ownWork`: name the uncommitted files and the number of unpushed commits. Ask: **take it along, start without it, or cancel**. Files in `leftOut`, such as .env, never follow. To take it along, run `kugg attach --own-work`. If it says that it left more files out because the repository's `.gitignore` names them, tell the user which. Pass the returned ID in `attachments` and add this to the request: "The attached own-work.patch.txt is my own unfinished work. Before changing code, apply it in the worktree with git apply --3way and commit it on its own. Ask me if it conflicts."
- `baseBranch` differs from `defaultBranch`: ask which of them to start from.
- `pushProblem`: this computer cannot push. Say that work on the user's own runner will stop where the board wants to push, such as at a pull request. Ask whether to go on.

## Start once

One card can change several repositories of the workspace. Pass the one the user stands in as `repo` and the others the request names as `otherRepositories`. Check each link as above and ask before adding one. Each changed repository gets its own worktree, branch and PR. The user may also ask for all repositories in the workspace. Confirm unclear boundaries. Several requests at once are separate cards and do not disturb each other.

Pass the original request to `create_card` with the selected board and applicable repository details. For creation pass `cli` as the agent CLI this session runs in (`claude`, `codex` or `copilot`) and `model` as this session's own model ID, unless the user names others: steps that inherit the harness and model run on them, and pinned steps keep their own. Omit either one you cannot tell. For takeover omit `cli` and `model` unless the user requests them. Supply `reference` when requested. Pass `tags` with one or two words for what the job is about, such as Security or Payments. Use the user's or the ticket's own tags first, then names the board already has in `list_boards`. Do not ask about them. Use `team` only on explicit request. If an MCP call fails, distinguish a tool error from a disconnected server. Recheck status before repeating a read. Never blindly repeat a write. If creation times out, check `list_cards` before retrying.

### Images and other files

When the user wants the card to have a file, pass it on instead of describing it. Kugg takes PNG, JPEG, GIF, WebP, PDF and UTF-8 text files, at most 10 files of 8 MiB each and 20 MiB together.

1. Find each file on disk. An image pasted into the chat may exist only in the conversation. If you have no path to it, ask the user to save it and give you the path, or to add it under **New job** in the dashboard. Never recreate an image or send a description in its place without saying so.
2. Name the files and say that the runner and its model provider receive them. Upload only files the user named for this card. Never upload credentials.
3. Run `kugg attach <path>...` and pass the returned `id` values as `attachments` to `create_card`. An ID works for one card and expires after a day. If the command or the argument is missing, ask the user to update Kugg. Do not start the card without the files unless the user agrees.

A link stays in the request as text. The agent can open it only if it has web access and the page needs no sign-in. Offer to attach the file instead when it does. Files cannot be added to a card that already exists.

## Take over the same card

Inspect `get_card` first. Keep the existing board, card and repository. Use `take_over_card` only on request. For live queued work copy the exact `queuedAssignment`. Never stop an active run without an explicit request. If the assignment changed, report the current owner and stop.

When `get_card` shows `unpushedWork`, the code exists only on the named person's computer. Tell the user who and ask: start over from the step it names, or wait for that person. Starting over keeps the card and its finished planning, and leaves the other person's files alone. Only on that choice call `take_over_card` with `startOver: true`.

When a card shows `oldWork` of this user, say that a colleague finished it and that their old worktrees remain. Ask whether to throw them away, then call `settle_old_work`. Never throw away unpushed work without a yes.

For a private draft, prefer paired recovery. If `restartWithoutDraft` is offered, explain the commit in `handoffNote`, that the card will lose access to the draft, and that newer edits stay on the original machine. Ask whether to redo this step from that commit with the new owner or team. Wait for explicit agreement to this loss before copying the exact `restartWithoutDraft` value into `take_over_card`. Supply the new owner's Git name or the explicitly requested team. Omit discard, queued assignment and instructions. On refusal or a changed draft stop and report the current state. Never substitute this action for resume.

## Resume here

For `/factory resume here <card> on <board> from <server> interruptedAt <timestamp>`, call `get_card` on that exact board and card. Confirm it offers `resume` and its `updated` instant still matches the copied timestamp. If anything differs, ask for a fresh command from Jobs. Never replace the copied timestamp or server with current values.

Call `resume_card_here` with the copied `card`, `board`, `server` and `interruptedAt` unchanged. The personal runner on this computer gets one attempt. The existing card keeps its owner, repository and agent. Report the last accepted commit when available. Report recoverySavedAt and recoveryStatus when present. Only the last encrypted draft can follow a paired personal runner. Newer edits may remain local. Never ask for a pairing key. Direct the owner to the private kugg recovery prompt. If the tool is absent or refuses, explain why and stop. Never fall back to another tool, switch servers, discard work or start a replacement. On success follow this same card as usual.

## Follow through

Share the card ID and URL. Follow the board and card returned by each turn, including handoffs.

- While `working`, call `wait_card` with `stopOnStep: true`. Carry `stepCount` and `eventCount` forward as `afterSteps` and `afterEvents`. Report each new step summary once. A quiet wait window means wait again.
- When `waiting`, ask the exact question, wait for the user and pass their answer to `answer_card`. Never invent approval or discard unfinished work.
- On `done`, give the result and relevant links. On `failed` or `stopped`, report the reason and any preserved progress. Use `resume_card` or `stop_card` only on request. Require an explicit request for cancellation or discarding work.

## When the card needs Git

When a card asks which repository to use, show that question and offer three choices: connect an existing checkout, set up a new repository, or continue without one. To continue without, call `answer_card` with `continue without a repository`. The work is then saved as files on the card. Finished steps are kept. Without a choice, leave it waiting. Never answer a repository question with "yes" or start a replacement card.

1. For an existing checkout follow the link checks above. For a new one, confirm the destination folder, base branch and initial commit. Check the destination and its parent for existing Git history. Use a new empty directory outside Kugg storage. Only with approval run `git init -b main` (or the agreed branch) and `git commit --allow-empty -m "Initial commit"` there. Verify the branch and commit. Stop on failure. Never stage the user's folder or the card's private files.
2. A hosted PR needs a remote. Ask for the host, owner, repository, visibility and permission before creating a hosted repository, setting origin or publishing the initial branch. Verify the destination is empty and matches the approved identity before the first push. Never overwrite a remote. Finish setup before binding the card. Do not silently substitute local delivery for a requested PR.
3. Run `kugg checkout` again, verify the workspace link and runner as above, and re-read `get_card`. If still waiting at the same repository question, call `answer_card` with that card, board, visit and verified full identity. If the card or question changed, follow its current state. Preserve any earlier card files for the assigned agent.

## Optimize a skill

Choose the workspace and skill. Use Kugg card analysis by default. Explain that the runner and model provider receive the skill instructions, measurements from matching cards, ratings and suggested improvements. A model call may cost money. Wait for explicit consent to this input.

Call `optimize_skill` with the workspace, skill, selected `cli`, `source: cards` and `confirmed: true`. Omit repository. If the person explicitly chooses SkillOpt instead, obtain separate consent to analyze up to five recent Claude or Codex sessions from the last 72 hours and send excerpts, project context and skill instructions to the provider for several paid calls. Only then specify the transcript source and repository. Use Agents to choose an external SkillOpt runner.

Follow `get_skill_optimization` until it ends. Show the evidence, changed instructions and how to verify the result against comparable tasks. No matching cards means no model call. Never substitute transcripts without consent.

When the run made a suggestion, show the proposed edits and any warning and ask whether to apply it. Call `apply_skill_proposal` only after an explicit yes. Use `revert_skill_proposal` when asked to undo one. Without a suggestion, say what the report says and stop.

For earlier suggestions call `list_skill_proposals` and handle each pending one the same way.
