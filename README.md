<p align="center">
  <img src="https://raw.githubusercontent.com/jnormen/kugg/main/docs/brand/kugg-logo.svg" alt="Kugg AI Factory" width="184" height="184">
</p>

<h1 align="center">Kugg</h1>

<p align="center">
  Run AI coding tasks on a board you control.
</p>

<p align="center">
  <a href="https://github.com/jnormen/kugg/actions/workflows/build.yml"><img src="https://github.com/jnormen/kugg/actions/workflows/build.yml/badge.svg?branch=main" alt="Build Kugg on main"></a>
</p>

<p align="center">
  <a href="#installation">Install</a> ·
  <a href="#quick-start">Quick start</a> ·
  <a href="#updates">Update</a> ·
  <a href="https://github.com/jnormen/kugg/blob/main/docs/workspace.md">Handbook</a> ·
  <a href="#github-actions">Builds</a>
</p>

Describe a task in your terminal or agent chat. Kugg creates a card, runs the steps your board defines and asks for input when a decision needs you. Follow the work in the dashboard, inspect the diff and read the agents’ reports on the same card.

A **workspace** groups repositories, boards and jobs. Try the demo board, build your own in the editor or define it in YAML. The CLI includes the dashboard, a local worker and an MCP bridge for Claude Code, GitHub Copilot CLI and Codex.

## Installation

Install the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) and [Git](https://git-scm.com/downloads). To run agent tasks, install and sign in to a supported agent CLI. You can try the dashboard first.

### Install a GitHub Actions build

**Using a browser** (all platforms)

1. Sign in to GitHub and open [Build Kugg on main](https://github.com/jnormen/kugg/actions/workflows/build.yml?query=branch%3Amain+event%3Apush).
2. Open the latest successful run. Under **Artifacts**, download **kugg-nuget**.
3. Extract the ZIP into an empty folder called `nuget`. Open a terminal in its parent folder and run the commands below. The same commands work for a first install and an upgrade.

```sh
dotnet tool update --global Kugg.Cli --source ./nuget
kugg --version
```

**Using GitHub CLI** (macOS or Linux)

With [GitHub CLI](https://cli.github.com/) signed in (`gh auth login`), paste this block into Bash or Zsh. It downloads the latest successful push to `main`. You can run it outside a checkout.

```bash
(
  set -e
  repo=jnormen/kugg
  run=$(gh run list --repo "$repo" --workflow build.yml --branch main \
    --event push --status success --limit 1 --json databaseId --jq '.[0].databaseId // empty')
  test -n "$run" || { echo "No successful build on main." >&2; exit 1; }
  packages=$(mktemp -d)
  gh run download "$run" --repo "$repo" --name kugg-nuget --dir "$packages"
  dotnet tool update --global Kugg.Cli --source "$packages"
  kugg --version
)
```

If the shell cannot find `kugg`, reopen your terminal and check that the .NET tools directory is on `PATH` (`$HOME/.dotnet/tools` on macOS and Linux, `%USERPROFILE%\.dotnet\tools` on Windows).

The ZIP also contains `Kugg.Runner`. Only install it if you need a [separate worker](https://github.com/jnormen/kugg/blob/main/docs/runners.md). From the parent of the extracted folder, run `dotnet tool update --global Kugg.Runner --source ./nuget`.

## Quick start

Open the dashboard to explore **Demo Workspace**. It runs locally on your machine.

```sh
kugg dashboard
```

Choose a workspace to see **Jobs** or use its **Boards** shortcut to view the board. Open **Settings → Overview** to manage repositories and edit boards. To keep your own changes to the demo template, create a **Local** workspace and import the template there.

Run `kugg` in an interactive terminal for guided setup. On first use it installs the `/factory` skill and registers the `kugg mcp` bridge with your agent CLIs. You can then type `/factory <your task>` in an agent chat or start a card from a project directory.

```sh
kugg run "Add pagination to the orders API"
```

| Command | What it does |
| --- | --- |
| `kugg cards` | List active cards. |
| `kugg watch 001` | Follow a card in the terminal. Use the ID from your board. |
| `kugg answer` | Answer a question or request rework. |
| `kugg resume` | Resume a failed or stopped card. |
| `kugg status` | Check the server, active cards and agent connections. |
| `kugg init` | Repeat setup after changing agent CLIs. |
| `kugg down` | Stop the local server and keep your boards and cards. |

In **Jobs**, **Create** puts a card in the board’s configured entry column. Use **Copy CLI command** on a waiting card to start it from an agent CLI. The [MCP guide](docs/mcp.md) explains how live progress and questions appear in chat.

> **Local use** · The server currently has no user login or per-runner credentials. Keep it on a trusted machine and bound to localhost. See the [deployment plan](docs/spec-delad-server.html#kvar).

## Updates

Repeat either [installation method](#install-a-github-actions-build) to get a new GitHub build. Each artifact is a ZIP of NuGet packages kept for **30 days**. If it has expired, a maintainer can open [Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml), select **Run workflow** on `main` and share the new run. Use the browser instructions for a manual run.

**Automatic updates are opt-in.** Kugg does not poll GitHub Actions. You can check an extracted folder for a newer stable CLI version and install it with the following commands.

```sh
kugg update --check --source ./nuget
kugg update --source ./nuget
```

For updates when the interactive shell starts, set `KUGG_NUGET_FEED` to an absolute path to a trusted package directory or an HTTPS NuGet v3 index with anonymous read access. If you choose a directory, put new packages there yourself. For authenticated feeds, use `dotnet tool update` with your NuGet credentials.

## GitHub Actions

[Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml) runs on pushes to `main` or `master`, pull requests, tags starting with `v` and manual runs. The [workflow file](.github/workflows/build.yml) defines these steps.

| Step | Result |
| --- | --- |
| Build | Compile the Release solution, including Aspire. |
| Test | Run all non-browser tests and a Chrome smoke suite. Version tags and manual runs with **Run the full Chrome suite** selected run all Chrome tests. |
| Pack | Create `Kugg.Cli` and `Kugg.Runner` as .NET tool packages. |
| Verify | Install both packages on the temporary build machine, check the CLI version and register a test repository with the worker. |
| Download | Upload both packages as `kugg-nuget` and add instructions to the run summary. |

To ship an update, bump the version in the [CLI project](src/Kugg.Cli/Kugg.Cli.csproj) or [runner project](src/Kugg.Runner/Kugg.Runner.csproj) before pushing. A tag alone leaves the package versions unchanged. The workflow currently creates build artifacts only. It does not publish to a NuGet feed or create a GitHub Release.

## Build from source

Run these commands from the folder containing `Kugg.slnx`.

```sh
dotnet build Kugg.slnx -c Release
dotnet pack src/Kugg.Cli -c Release --no-build -o artifacts
dotnet tool update --global Kugg.Cli --source ./artifacts
kugg --help
```

To run directly from source, use `dotnet run --project src/Kugg.Cli -- --help`.

### Run from a checkout

Run `./start.sh` on macOS or Linux, or `./start.ps1` in PowerShell. This starts the local server with its built-in worker. Pass `dashboard` to open Workspaces and `down` to stop the server. The scripts also accept `stop` alone for compatibility. To run a server with external workers, see [containers](docs/architecture.md#the-server-in-a-container).

### Connect to a server

Use `kugg connect <url>` to change the server for the CLI and its MCP clients. Use `kugg runner` to run a worker and `kugg connect local` to switch back to local startup.

### Packaged skills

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

The [developer guide](docs/workspace.md#build-a-board-that-asks-for-help) builds a complete repository-free board. The [architecture guide](docs/architecture.md#from-workspace-yaml-to-a-running-card) follows the files into a running card. For release work, see the [current verification plan](docs/spec-delad-server.html#kvar).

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

Aspire starts `Kugg.Server` on http://localhost:5180 (Workspaces, health at `/health` and MCP at `/mcp`) so a CLI dashboard can still use 5171. Aspire opens its own dashboard on http://localhost:15180. The table lists the available diagnostics.

| What | Where in Aspire |
| --- | --- |
| A trace per run of a card (`card run`, linked to the request that started it), with a span per step it visits (`step <id>`) and per agent run (`invoke_agent <id>`, tagged as OpenTelemetry's GenAI conventions: operation, agent, model, tokens) | Traces |
| A span per MCP tool call (`tools/call list_boards`), failed calls marked | Traces |
| `kugg.card.runs` (by the stage a run left the card in, including `failed`), `kugg.step.duration`, `kugg.agent.duration`, `kugg.agent.cost` (reported USD or converted Copilot credits), `kugg.agent.tokens` (uncached input, output, cache read and cache write); MCP's `mcp.server.operation.duration`; HTTP and runtime metrics | Metrics |
| A card that failed, and what ASP.NET Core logs | Structured logs |

`aspire otel spans kugg` shows the same spans in the terminal. Without Aspire (`Kugg.Server`
alone, or the CLI's dashboard) nothing is exported and the spans cost nothing.

Point an agent CLI at http://localhost:5180/mcp (see the handbook) to see its calls arrive.

## Documentation

- [Architecture](docs/architecture.md) covers the parts, who talks to whom in which protocol, a card from start to end in diagrams, and how to run a server with external workers.
- [Workspace handbook](docs/workspace.md): boards, steps, agents, routes and the dashboard.
- [Step reference](docs/factory.schema.yaml): workspace resources and the fields of a step.
- [Incidents](docs/incidents.md): faults that happened, their causes and the rules they left behind.
- [Kugg over MCP](docs/mcp.md): the tools, how a card runs when a CLI starts it, and what MCP can and cannot push.
- [Server and runners](docs/runners.md): a server that keeps the cards, and runners that do their work on the machines that have the repositories.
- [Target architecture and deployment modes](docs/spec-delad-server.html#mal), [next steps](docs/spec-delad-server.html#kvar) and [acceptance checks](docs/spec-delad-server.html#prov) (Swedish).
