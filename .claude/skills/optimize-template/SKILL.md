---
name: optimize-template
description: Review how Kugg's shipped templates perform on real boards and improve their YAML and skills in this repository. Use for /optimize-template and requests to make the template better from findings, insights or card reports.
---

# Improve the shipped templates

The templates are source in this repository. A workspace that inherits one receives the change when the owner updates Kugg. Never edit an installed workspace to improve a template: the next update restores it.

| What | Where |
| --- | --- |
| Standalone Dark Factory board | `src/Kugg.Core/Boards/Template` |
| Enterprise boards (Orchestrator, Bug Factory, Dark Factory overrides) | `src/Kugg.Core/Boards/Enterprise` |
| Skills every template uses | `src/Kugg.Core/Boards/Skills` |
| Workspace guidelines | `src/Kugg.Core/Boards/Guidelines` |
| Scripted agents that drive the route tests | `tests/Kugg.TestAgent/Program.cs` |

Read `AGENTS.md` and `docs/incidents.md` first. Strategy belongs in YAML, skills and instructions. Do not solve a template problem in the engine.

## 1. Collect evidence

Use what the owner gives you: pasted findings, a card ID, or a workspace to look at. Without any, read the Kugg MCP tools for a workspace that inherits the template (ask which when there are several):

- `get_insights` per board, and across boards: steps that send cards back or stop them, cost and time per step, human wait.
- `list_cards`, then `get_card` and `read_card_file` for the cards behind an outlier. Read the reports of the step that looks wrong and the step before it.
- `list_skill_proposals` for what optimizer runs suggested in team workspaces.
- `list_memory` for rules owners keep adding by hand: a rule several boards need belongs in the template.

A single card is an anecdote. Say how many cards a finding rests on.

## 2. Turn evidence into findings

For each finding state what happened, on how many cards, what it cost (time, money, an owner's attention) and which file causes it. Typical causes:

- A step runs work the card does not need. Fix the route condition or add a route.
- A skill asks the owner something the request or repository already answers. Fix the skill.
- A skill's report format does not match what the next step or the dashboard reads. Fix the format on one side.
- A model or effort is heavier than the step needs.

Drop a finding you cannot tie to a file. Drop one that only reflects one team's preference: that belongs in their workspace.

## 3. Propose, one at a time

Show each proposed change as the lines you would edit, with the evidence and what gets worse if you are wrong. Ask the owner yes or no before editing. Do not batch decisions.

## 4. Make the change

- Edit the template source. Keep step names, IDs and outcomes meaningful to someone who never saw the old ones.
- A new or changed route needs a case in `tests/Kugg.Browser.Tests/Workflow` and, when agents must behave differently, in the test agent.
- Update `docs/workspace.md` where it describes the route or skill.
- Run `dotnet build Kugg.slnx -c Release` and `dotnet test --solution Kugg.slnx -c Release --no-build`.

The tests prove the routes, not the judgment of a real agent. Say that plainly when you report. When the change alters what agents decide or write (a skill's wording, a route condition, a model), offer the blind comparison below before it ships.

## 5. Compare blind, old template against new

Run the same requests through both templates and let a judge that cannot tell them apart say which result is better. Ask the owner first: it runs real agents twice per request and costs accordingly. Never run it against a real repository: cards commit, open pull requests and merge.

**Set up two servers from source**, each with its own home and its own throwaway repository:

1. Make two scratch repositories with the same small project and one commit each, and no remote. Without a remote the pull request skill merges locally.
2. Check the old template out beside this one: `git worktree add <scratch>/base <commit before the change>`.
3. Build both, then start one server per repository, from inside it:

       KUGG_FACTORY_HOME=<scratch>/home-old dotnet run --project <scratch>/base/src/Kugg.Server -c Release -- --port 5191
       KUGG_FACTORY_HOME=<scratch>/home-new dotnet run --project src/Kugg.Server -c Release -- --port 5192

   Without `--runners` a server runs the steps itself. Each makes a demo workspace that inherits its own template. Leave the owner's server on 5171 alone.

**Run the same requests on both.** Pick three to five requests that exercise what changed, plus one that should be unaffected. Start each on the board that accepts new cards (`GET /api/boards` lists them):

    curl -sS -X POST http://localhost:5191/api/workspace/run \
      -H "Origin: http://localhost:5191" -H "X-Kugg-Dashboard: workspace" -H "Content-Type: application/json" \
      -d '{"workspace":"<board id>","request":"<request>","tool":"claude","auto":true}'

Follow a card with `GET /api/card/wait?board=<board>&card=<card>&stream=1`. Answer a question the same way on both servers, or count it against the template that asked.

**Collect per card:** the diff of the card's branch in its scratch repository, the reports under `<home>/cards/*/jobs/<card>/`, the steps it visited, cost, elapsed time, questions to the owner and returns to an earlier step.

**Judge blind.** For each request give a fresh subagent the request and the two diffs with their final reports, labelled A and B in an order you choose at random and keep to yourself. Remove board names, step names, timings and costs from what it sees: they give the template away. Ask which result better does what was asked, what each got wrong, and how sure it is. Use a different model than the one that built, when one is available.

**Report** per request: the judge's choice with its reason, then the numbers side by side. The new template wins when the judge prefers it or cannot tell the results apart and it is cheaper or faster. A handful of requests shows a direction, not a proof: say how many ran, and call a split result a split.

Stop both servers, remove the worktree (`git worktree remove <scratch>/base`) and the scratch folders when done.

## 6. Deliver

Commit on `main` when the owner asks. The owner works trunk-based: no feature branches. Report what changed, what the tests cover and what only a real run can show.
