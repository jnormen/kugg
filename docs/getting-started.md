# Get started with Kugg

The [README](../README.md) has the short version. This page holds the details.

## Start the dashboard

Start Docker Desktop or Podman first. In local mode the dashboard command starts a server container on localhost and a separate runner on your machine. The installed CLI pulls the matching server version from GHCR when needed.

**Existing installations** use a new persistent volume for the container. Your native workspaces stay in their original folder. They are not imported automatically. See [server storage and native access](architecture.md#the-server-in-a-container).

```sh
kugg dashboard
```

**Demo Workspace** uses the **Enterprise** template with four linked boards. An untouched demo from a previous installation upgrades automatically. To switch a customized demo, choose **Settings → Overview → Edit workspace → Inherit template updates → Enterprise**, confirm the replacement and save. **Orchestrator** routes bugs and issues to **Bug Factory** and planned screens to **UX Factory**. Service work, including MCP tools and REST APIs, goes to **Dark Factory**. Intake asks when the scope is unclear. After UX approval, the same card goes to Dark Factory for planning, build and test, publication, independent review and merge. Clear low-risk work can go straight to Build. Choose **Jobs** to start a card or **Boards** to see the workflow. Open **Settings → Overview** to manage repositories and edit boards.

Choose **New workspace → Start with → Enterprise template · 4 boards** for an independent copy of the demo workflow. Check **Inherit template updates** if you want Kugg to replace inherited board definitions when the template changes. You can turn updates off for individual boards in **Edit workspace**. See the [enterprise demo guide](workspace.md#enterprise-demo) for example requests and handoffs.

To [build your own board](workspace.md#build-your-first-board-without-git), choose **Settings → Boards → New board**. Start with one step and its end states. Leave **Repository** at **None** for a report or design proposal. Name a result, select it as an input on the next step and connect the route. Preview with **Test a job**, then **Publish**.

**GitHub Factory** is an optional single board for a trusted GitHub repository. Its six steps are three agent steps and three GitHub actions: open a checked change, merge it and watch the checks after merge. Automatic merge requires separate authorization and strict branch protection. [Configure your personal runner](runners.md#enable-the-github-pull-request-action) first.

**Dark Factory**, **Bug Factory** and **UX Factory** also work as standalone templates. Prepare checks a specification before implementation. UX Factory drafts mockups using project rules. Request revisions or approve the design, even with automatic checkpoints. Standalone UX ends with the approved brief and images.

For a factory that belongs to one checkout, choose **New workspace → Storage → Repo · create in a Git repository** and enter its root folder. Kugg saves the definitions in `.kugg/workspaces/<id>/`. After cloning, choose **Repo · open existing workspace** and enter that workspace folder. Kugg remembers your choice locally and never scans other repositories. [See workspace storage and modes](workspace.md#workspaces-own-the-boards).

For coding tasks, install [Git](https://git-scm.com/downloads) and sign in to a supported agent CLI. Run `kugg` in an interactive terminal for guided setup. On first use it lists Claude Code, Codex and Copilot CLI, shows which are installed and connected, and asks which ones to connect to the `kugg mcp` bridge and `/factory`. The others stay untouched. `kugg dashboard` asks the same question if you start there. You can then type `/factory <your task>` in an agent chat or start a card from a project directory. Chat uses the only visible workspace or asks you to choose among several. If your project is missing from that workspace, chat asks before linking it. Declining cancels the request before a card starts.

```sh
kugg run "Add pagination to the orders API"
```

| Command | What it does |
| --- | --- |
| `kugg cards` | List active cards. |
| `kugg watch 001` | Follow a card in the terminal. An active watch retries interrupted reads until the server returns or you press Ctrl+C. Access errors stop the watch. |
| `kugg answer` | Answer a question or request rework. |
| `kugg resume` | Resume a failed or stopped card. |
| `kugg server` | Choose Local or Remote and control whether a remote server can run jobs on this computer. |
| `kugg lint <workspace-folder>` | Check [workspace YAML](workspace.md#what-do-i-configure-in-yaml) without publishing. Accepts a workspace folder, `workspace.yaml`, a repo root with `.kugg/workspaces`, or a standalone agent folder or `agent.yaml`. |
| `kugg status` | Check the server, active cards and agent connections. |
| `kugg init` | Choose which agent CLIs to connect to MCP and `/factory`, or connect them again. Name them with `--cli claude` or `--cli all`. Disconnect with `--remove claude`. Use `--no-start` for offline setup. |
| `kugg checkout` | Show the repository identity, branch and user for this project. Use `--register` to make it available to the selected personal runner. |
| `kugg skillspector install` | Install the optional static [skill scanner](workspace.md#check-a-skill) on the local dashboard host. Use `kugg skillspector check` or `kugg skillspector remove` to verify or remove it. |
| `kugg skillopt install` | Install the optional SkillOpt tool in a private Python environment. Use `kugg skillopt check` to check PyPI. |
| `kugg down` | Stop the local server and keep your boards and cards. |

On **New job**, **Create job** puts a card in the board’s configured entry column. Use **Copy CLI command** on a waiting card to start it from an agent CLI. The [MCP guide](mcp.md) explains how live progress and questions appear in chat.

> **Local use** · Keep the local server on localhost. Use `kugg dashboard` to sign in to a CLI-managed container. A [protected pilot](architecture.md#private-aks-ingress) requires a private TLS ingress, an identity provider and [workspace grants](architecture.md#shared-access). Configure grants before upgrading a shared server.

## Standalone agents

Open **Agents** in a workspace to write an `AGENT.md`, pick a model and CLI, and run it locally or on a team runner. Schedules are opt-in and need a running server. **Insights → Improvements** finds problems that came back in several jobs and suggests small changes to skills. **Agents → Optimize** uses matching factory cards and evaluation feedback by default. Choose SkillOpt only for optional CLI session analysis. Review proposals in **Agents → History** and apply the ones you want. [Agent YAML, scheduling and session privacy](workspace.md#standalone-agents).

## Updates

The global `kugg` command checks [GitHub Releases](https://github.com/jnormen/kugg/releases/latest) on interactive startup. It verifies and installs a newer version automatically. After an update, run `kugg` again. If installation fails, the shell displays the error and continues on its running version. Use `kugg update` to retry.

Use `kugg update --check` to check manually or `kugg update` to install now. Set `KUGG_NUGET_FEED=off` to disable automatic checks. See [update sources](architecture.md#update-sources) for other options.

To require a checksum obtained independently of the release or feed, set `KUGG_CLI_SHA256` for the CLI and `KUGG_RUNNER_SHA256` for a separately installed runner. Use each exact package's 64 hexadecimal digits. A mismatch blocks installation of that package. Change the pins before installing another version.

## Connect to a server

Run `kugg`, press **↓**, choose **server → Remote** and enter your team's HTTPS address.
Then pick **dashboard**. You can also switch and open it in one command.

```sh
kugg dashboard https://kugg.example.internal
```

The CLI verifies the server, saves it and configures the standard MCP bridge and `/factory` on first use.
When prompted, allow jobs only if you trust everyone with access to that server.
Choosing **No** keeps Dashboard and MCP connected with remote execution on this computer turned off.
Change this later under **server**. A browser visit alone cannot grant access.

Next time, just choose **dashboard**. Select **server → Local** or run `kugg dashboard local`
to return to the container. Running steps finish on their original server.

For a trusted pilot, see [private AKS ingress](architecture.md#private-aks-ingress).
Shared access requires an identity provider. Jobs need a matching [runner](runners.md).
Use **Runners** to see connected computers. For a stopped or failed personal card,
choose **Resume in CLI** to [continue on another computer](workspace.md#continue-on-another-computer). For manual selection use **Resume… → Advanced options → Resume on**.
To resume unfinished code, pair your personal runners with `kugg recovery` before starting work. [How it works](workspace.md#how-it-works) shows where code lives and what survives a lost laptop. Only the last saved draft can travel.

When changing the MCP target with `kugg init`, review the result for each client. Kugg leaves a Codex or Copilot entry with server-specific credentials unchanged if the destination changes. Configure credentials separately for the new target. If an older personal runner has no version marker, ordinary commands still work. To replace it, disable the personal runner with `kugg server`, let active steps finish and enable it again.

## Packaged skills

Open **Guide → Handbook** in Kugg. Start with **Set up a board** or compare **Enterprise** and **Dark Factory**. Each topic has a shareable HTML address under `/guide/wiki/`. **Reference** holds the field definitions and YAML examples.

Open **Handbook → Skill guides** to search the shipped skills by task, decision or ID. For the active copy on your board, open **Skills → select a skill → Guide**. You can also browse the [reader guides by task](skills.md).

The [board sources](../src/Kugg.Core/Boards/) include global skills in `Skills/`, editable workspace defaults in `Guidelines/` and the chat launcher in `Chat/factory/`. Kugg.Core embeds these files directly, including companion documents. No external plugin is needed. The factory uses stable skill IDs so custom boards and overrides keep working.

Global updates refresh managed `/factory` files and align an installed standalone runner. Use `kugg init --refresh-skills` to refresh installed copies without changing MCP settings. Local edits with receipts stay in place. If only the guide has a valid receipt and the launcher has none, Kugg backs up the old launcher before upgrading it. Explicit `kugg init` backs up unrecognized or locally edited launcher files beside the originals before replacing them. The interactive shell accepts both `init` and `kugg init`. Reopen the agent session. Check any project-local `/factory` overrides separately. Existing local workspace customizations are preserved. The sample health check uses the target repository's own lint and analysis tools when available.

## User-defined factories

YAML, models, instructions, skills, triggers, outcomes and routes define a factory.
The shipped board is an editable example. Its step and agent names have no special
meaning to the engine. Steps may be combined, reordered or replaced, and a factory
may have no PR or merge work. See the [factory contract](workspace.md#factory-contract).

The example's PR skills describe how to prepare, review and complete a pull request. Changes and Reports retain a saved diff, one current summary and historical member reports.
These artifacts and the accepted source commit follow the card to another worker.

See [Default board routes](workspace.md#default-board-routes) for the diagram, including the Intake shortcut, owner approvals and returns to Build.

The [developer guide](workspace.md#build-a-board-that-asks-for-help) builds a complete repository-free board. The [architecture guide](architecture.md#from-workspace-yaml-to-a-running-card) follows the files into a running card. For release work, see the [current verification plan](spec-delad-server.html#kvar).
