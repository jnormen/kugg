# Start or follow a card

When starting or claiming a card, let the runner select its tool unless the user chose one explicitly. A chat in one client can launch work on a runner using another.

When a stopped or failed card has a private draft, explain paired recovery first. If the owner wants a colleague to start over, read the commit and the warning in `handoffNote`. Ask for explicit consent to lose the card's access to that draft and redo the step from this commit. With consent, send the offered `restartWithoutDraft` value and the new Git name or explicitly requested team. Preserve the original checkout. Never combine this with discard, new instructions or a queued claim. A stale value requires a fresh decision.

Read `list_workspaces`. With one visible workspace, use it. With several, use the one that has the current repository. If none or several have it, ask for a choice by name and ID unless the user already selected one. With none, stop. Then choose an eligible board in that workspace. A card already created in Jobs keeps its ID. Inspect `get_card` before takeover. For a live queued card send its `queuedAssignment` unchanged. If a runner or another person won the race, report the current state and ask before any new action. For a new request, use creation.

| Starting point | What to send |
| --- | --- |
| The card already has a repository | Keep it. Omit repository and branch on takeover. |
| An attached checkout | Run `kugg checkout` in the project. Send its repository identity, Git user and the base branch it returns, even for an initial step without Git. |
| A specific repository chosen on another machine | Send its attached identity. Let the worker find its branch. |
| Outside Git with no repository selected | Start without repository or branch. |

To send a screenshot, save it and name its path, for example `/factory fix the export dialog, see ~/Desktop/export.png`. The launcher uploads it with `kugg attach` and gives the card its ID. A picture that exists only in the chat has no path, so save it first or use **New job** in the dashboard.

A checkout without a remote uses its Git root, including when chat starts in a subfolder. Check the full identity in the selected workspace. If missing, ask “Add example.org/team/web to Demo Workspace (demo-workspace) before starting this job?” A yes allows a persistent link. A no ends the request without a card. Wait on ambiguous answers. Never silently omit the repository or move a checkout.

For external runners check `runner_status`. After consent, if necessary, register the checkout with `kugg checkout --register` on an approved personal runner or `kugg-runner register <git-root>` on a standalone runner. Registration alone grants no workspace membership. Use `attach_repository` with the chosen workspace ID, `confirmed: true` and the advertised `runnerRepository`. For a checkout on the server use `path` instead. Verify the link with `list_workspaces`. Stop if unsupported or refused. Undo with `detach_repository`. Outside Git, wait until the card needs a repository. Offer an existing checkout or a new project. Confirm the new folder, base and initial empty commit first. A hosted destination and its visibility, initial push and persistent link each need permission. Verify setup and answer the same waiting visit with the final identity. Without Git, *continue without a repository* saves the work as files on the card.

For example, a research step can finish without Git. If the card later asks which repository to use, relay the question, wait for the owner, check workspace membership and consent as above, then send the answer on that same card and visit. Follow the returned board and card IDs after any handoff. A workspace’s repository list is never a reason to guess the first checkout.

If an MCP request fails, check whether the server already applied it before considering another call. For interrupted personal runs, follow the dedicated recovery procedure in [the launcher](SKILL.md). A takeover can change the owner and must never substitute for recovery.

For a request covering several projects, use one card. Name the others in `otherRepositories`. Each changed repository gets its own worktree, branch and PR.

The job starts from the latest version on origin and never touches the folder you stand in. If you have uncommitted or unpushed work there, the launcher shows it and asks whether to take it along, start without it or cancel. Taken along, it is uploaded as one patch and the job commits it on top of the latest version. Files such as `.env` stay. For example, with a half-finished form in your folder, `/factory finish the form` asks first, and *take it along* gives the job your form.

## Optimize a skill

Confirm the skill, workspace, data shared and possible cost. Kugg uses assigned card measurements, evaluation scores and suggested improvements. With no matching evidence it stops. SkillOpt session analysis requires a separate explicit choice and consent. Follow the run, review the proposal and ask before applying it. A changed source requires fresh analysis. Undo only on request.
