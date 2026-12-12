# Kugg

Boards of AI agents that take a card from request to result: the standalone CLI (`Kugg.Cli` / `kugg`),
the boards and their engine (`Kugg.Core`), the dashboard and its MCP tools (`Kugg.Dashboard`), the
server (`Kugg.Server`, also as an image: `Dockerfile`) and the worker (`Kugg.Runner`).

## Installation

Install the .NET 11 SDK and Git. For agent work, install and sign in to a supported agent CLI.

### Install a GitHub Actions build

Sign in to GitHub, open [Actions → Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml) and choose a successful run from a trusted branch or tag. [Download the workflow artifact](https://docs.github.com/en/actions/how-tos/manage-workflow-runs/download-workflow-artifacts) named `kugg-nuget`. Extract it to an empty folder named `nuget`. From the directory containing that folder, run the following commands.

```sh
dotnet tool install --global Kugg.Cli --source ./nuget
kugg --version
```

Each successful run also includes a download link and GitHub CLI commands in the run summary.

The CLI includes a local worker. Install the separate worker only when a server delegates work to it.

```sh
dotnet tool install --global Kugg.Runner --source ./nuget
```

To update an existing CLI, download a newer package into a fresh folder and run `dotnet tool update --global Kugg.Cli --source ./nuget`. The artifact is a ZIP of packages, available for up to 30 days. It does not configure a NuGet feed.

### Build from source

Run these commands from the folder containing `Kugg.slnx`.

```sh
dotnet build Kugg.slnx -c Release
dotnet pack src/Kugg.Cli -c Release -o artifacts
dotnet tool install --global Kugg.Cli --source ./artifacts
kugg --help
```

For an existing global installation, use `dotnet tool update --global Kugg.Cli --source ./artifacts`. To run directly from source, use `dotnet run --project src/Kugg.Cli -- --help`.

### Updates

No update source is selected by default. To check a trusted local folder, run `kugg update --check --source ./artifacts`. Omit `--check` to install a newer stable version. The same source is used for discovery and installation. To enable automatic updates in the interactive shell, set `KUGG_NUGET_FEED` to an absolute directory of packages or an HTTPS NuGet v3 index with anonymous read access. For authenticated feeds use `dotnet tool update` with your NuGet credentials.

## Quick start

1. **Just run `kugg`** — draws the animated Kugg banner & version, checks for updates when configured,
   installs the global `/factory` skill and registers the auto-starting `kugg mcp` bridge on first run
   (Claude Code, GitHub Copilot CLI, Codex — no Docker needed), and opens the interactive prompt
   (press `↓` or `/` to browse every command with descriptions):

```powershell
kugg
```

Or run any command directly:

```powershell
kugg run "Add pagination to Orders API" # start a card and stream live at 0 tokens + inline Q&A
kugg dashboard                          # open Workspaces in your browser
kugg cards                              # list active cards across boards
kugg answer                             # answer a card waiting in Needs you (--rework for changes)
kugg resume                             # resume a failed or stopped card
kugg update                             # check for and install a newer kugg CLI
kugg status                             # server health, active cards, MCP & /factory setup
kugg init                               # optional: re-run setup (e.g. --server <url> or --http)
```

2. **Use `/factory` directly in Claude Code, Copilot CLI or Codex:**
   Just type `/factory <your task>` (or ask about cards). `kugg mcp` automatically starts the local
   Kugg server if it is not running and registers your current Git repository. `/factory` follows
   live progress, step summaries and questions directly in chat over MCP (`wait_card` with live
   `notifications/progress`) — no separate `kugg watch` terminal needed.

   In the browser, select a workspace for **Jobs**, or use its **Boards** shortcut for **Dashboards**. **Settings › Overview** lists that workspace’s boards and repositories. In **Jobs**, **Create** puts the card in the configured entry column. Use **Copy CLI command** on a waiting card to start it from an agent CLI.

3. **Point the CLI at another server**

   The connection setting changes the target address. The current server has no user login or per-runner credentials. Keep the port local. See the [shared deployment plan](docs/spec-delad-server.html#kvar).

```powershell
kugg connect https://kugg.your-team.example   # switches CLI and all MCP clients at once
kugg runner                                    # optional: run local worker steps for the shared server
kugg connect local                             # switch back to local auto-start
```

## Start from source

Run `./start.sh` on macOS or Linux, or `./start.ps1` in PowerShell. This starts the local server with its built-in worker. Pass `dashboard` to open Workspaces and `down` to stop the server. The scripts also accept `stop` alone for compatibility. To run a server with external workers, see [containers](docs/architecture.md#the-server-in-a-container).

## Packaged skills

The [board sources](src/Kugg.Core/Boards/) include global skills in `Skills/`, editable workspace defaults in `Guidelines/` and the chat launcher in `Chat/factory/`. Kugg.Core embeds these files directly, including companion documents. No external plugin is needed. The factory uses stable skill IDs so custom boards and overrides keep working.

Use `kugg init` to reinstall the bundled chat launcher after upgrading. Check any project-local `/factory` overrides separately. Existing local workspace customizations are preserved. The sample health check uses the target repository's own lint and analysis tools when available.

## User-defined factories

YAML, models, instructions, skills, triggers, outcomes and routes define a factory.
The shipped board is an editable example. Its step and agent names have no special
meaning to the engine. Steps may be combined, reordered or replaced, and a factory
may have no PR or merge work. See the [factory contract](docs/workspace.md#factory-contract).

The example's PR skills describe how to prepare, review and complete a pull request. Changes and Reports retain a saved diff, one current summary and historical member reports.
These artifacts and the accepted source commit follow the card to another worker.

See [Default board routes](docs/workspace.md#default-board-routes) for the diagram, including the Intake shortcut, owner approvals and returns to Build.

## Try the current factory

Start the server and worker with `./start.ps1` (or `./start.sh`), then open the dashboard with the same script and the `dashboard` argument. **Demo Workspace** follows `dark-factory`. On server startup it receives the template packaged with that server. To keep your own variant, create a **Local** workspace on the **Workspaces** start page and import the template there.

The [developer guide](docs/workspace.md#build-a-board-that-asks-for-help) builds a complete repository-free board. The [architecture guide](docs/architecture.md#from-workspace-yaml-to-a-running-card) follows the files into a running card. For release work, see the [current verification plan](docs/spec-delad-server.html#kvar).

## GitHub Actions

[Build Kugg](.github/workflows/build.yml) runs for pull requests, pushes to `main` or `master`, tags starting with `v` and manual runs. The workflow builds the Release solution including Aspire, runs all non-browser tests and a Chrome smoke suite, then packs and installs both tools in an isolated folder. It checks the CLI version and registers a temporary repository with the worker before uploading `kugg-nuget`.

Tags and manual runs with **Run the full Chrome suite** selected run every Chrome test. Package versions come from each tool’s project file. Bump the relevant version before distributing an update. A tag alone does not change it. Publishing to a permanent feed is a separate release decision.

## Run the tests

Install stable Chrome for the full suite. Edge is needed for the second browser pass.

    dotnet test --solution Kugg.slnx -c Release
    dotnet run --project tests/Kugg.Browser.Tests -c Release
    PW_CHANNEL=msedge dotnet run --project tests/Kugg.Browser.Tests -c Release

The last command uses shell environment syntax. In PowerShell, set `$env:PW_CHANNEL = 'msedge'` first.

The [tools/](tools/) directory holds the manual screenshot tools. `Kugg.TestAgent`
is the local stand-in for agents in the automated workflow tests. Documentation diagrams stay as Mermaid source and render
offline in the handbook and HTML plan; no generated diagram files are needed.

## Run it with Aspire

    aspire run

Aspire starts `Kugg.Server` on http://localhost:5180 (Workspaces, health at `/health` and MCP at `/mcp`) so a CLI dashboard can still use 5171. Aspire opens its own dashboard on http://localhost:15180. There you see:

| What | Where in Aspire |
| --- | --- |
| A trace per run of a card (`card run`, linked to the request that started it), with a span per step it visits (`step <id>`) and per agent run (`invoke_agent <id>`, tagged as OpenTelemetry's GenAI conventions: operation, agent, model, tokens) | Traces |
| A span per MCP tool call (`tools/call list_boards`), failed calls marked | Traces |
| `kugg.card.runs` (by the stage a run left the card in, including `failed`), `kugg.step.duration`, `kugg.agent.duration`, `kugg.agent.cost` (reported USD or converted Copilot credits), `kugg.agent.tokens` (uncached input, output, cache read and cache write); MCP's `mcp.server.operation.duration`; HTTP and runtime metrics | Metrics |
| A card that failed, and what ASP.NET Core logs | Structured logs |

`aspire otel spans kugg` shows the same spans in the terminal. Without Aspire (`Kugg.Server`
alone, or the CLI's dashboard) nothing is exported and the spans cost nothing.

Point an agent CLI at http://localhost:5180/mcp (see the handbook) to see its calls arrive.

- [Architecture](docs/architecture.md): the parts, who talks to whom in which protocol, a card from start to end in diagrams, and how to run a server with external workers.
- [Workspace handbook](docs/workspace.md): boards, steps, agents, routes and the dashboard.
- [Step reference](docs/factory.schema.yaml): workspace resources and the fields of a step.
- [Incidents](docs/incidents.md): faults that happened, their causes and the rules they left behind.
- [Kugg over MCP](docs/mcp.md): the tools, how a card runs when a CLI starts it, and what MCP can and cannot push.
- [Server and runners](docs/runners.md): a server that keeps the cards, and runners that do their work on the machines that have the repositories.
- [Target architecture and deployment modes](docs/spec-delad-server.html#mal), [next steps](docs/spec-delad-server.html#kvar) and [acceptance checks](docs/spec-delad-server.html#prov) (Swedish).
- [Logo](docs/brand/kugg-logo.svg).
