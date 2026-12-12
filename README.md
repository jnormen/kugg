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

### Install from GitHub Releases

**macOS and Linux** · Run this in a terminal to install or upgrade the global CLI from the [latest release](https://github.com/jnormen/kugg/releases/latest). No GitHub login or repository checkout is required.

```bash
curl -fsSL https://github.com/jnormen/kugg/releases/latest/download/install.sh | bash
kugg --version
```

The [installer](tools/install.sh.in) downloads the package for its release, checks its SHA-256 digest and calls the .NET SDK. The temporary directory is removed on exit. To inspect the script before running it, download it from the release page.

**Windows PowerShell** · The following commands download the release manifest, verify the CLI package and install it for your user account.

```powershell
$releases = 'https://github.com/jnormen/kugg/releases'
$info = Invoke-RestMethod "$releases/latest/download/kugg.json"
$version = $info.version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid version' }
$dir = New-Item -ItemType Directory -Path (Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))
try {
    $package = "Kugg.Cli.$version.nupkg"
    $file = Join-Path $dir.FullName $package
    Invoke-WebRequest "$releases/download/v$version/$package" -OutFile $file
    if ((Get-FileHash $file -Algorithm SHA256).Hash -ne $info.sha256) { throw 'Checksum mismatch' }
    dotnet tool update --global Kugg.Cli --version $version --source $dir.FullName
    if ($LASTEXITCODE) { throw 'Installation failed' }
    kugg --version
} finally {
    Remove-Item -LiteralPath $dir.FullName -Recurse -Force
}
```

If the shell cannot find `kugg`, reopen your terminal and check that the .NET tools directory is on `PATH` (`$HOME/.dotnet/tools` on macOS and Linux, `%USERPROFILE%\.dotnet\tools` on Windows).

The CLI includes a local worker. To install or upgrade a [separate worker](docs/runners.md) on macOS or Linux, use the same installer with the `runner` argument.

```bash
curl -fsSL https://github.com/jnormen/kugg/releases/latest/download/install.sh | bash -s -- runner
```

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

After a successful push to `main`, the next interactive launch of the globally installed `kugg` checks [GitHub Releases](https://github.com/jnormen/kugg/releases/latest). When a newer version is available, Kugg verifies the package and updates itself. Run `kugg` again to start the new version. Already running sessions and individual commands such as `kugg run` do not update in the background.

```sh
kugg update --check    # report the latest version
kugg update            # install it now
```

If you installed a build from before GitHub Releases, run the [installer](#install-from-github-releases) once to switch. Upgrade standalone runners separately.

To disable automatic updates, set `KUGG_NUGET_FEED=off`. For a private installation, set it to an absolute path to trusted packages or an HTTPS NuGet v3 index with anonymous read access. Override the setting for one check using `kugg update --source github`. When the update check cannot reach GitHub, Kugg continues with the installed version.

## GitHub Actions

[Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml) runs on pushes to `main` or `master`, pull requests, tags starting with `v` and manual runs. The [workflow](.github/workflows/build.yml) builds the Release solution with Aspire, runs all non-browser tests and a Chrome smoke suite, then installs and checks both packages on a temporary machine. Manually pushed version tags and manual runs with **Run the full Chrome suite** selected run every Chrome test.

**Publishing** · Only a successful push at the tip of `jnormen/kugg`’s `main` branch publishes a [GitHub Release](https://github.com/jnormen/kugg/releases). The workflow uses `0.2.<run number>` for both packages and creates the matching tag at the tested commit. Other workflow runs can leave gaps in the sequence. No manual version bump, tag or NuGet feed is required.

### Install a GitHub Actions build

For testing a particular build, sign in to GitHub, open its run and download **kugg-nuget** under **Artifacts**. Extract it into an empty folder called `nuget`. From its parent directory, run `dotnet tool install --tool-path ./test-tools Kugg.Cli --source ./nuget`. Only install builds you trust. These temporary artifacts expire after 30 days. Release downloads are stored separately.

## Build from source

Run these commands from the folder containing `Kugg.slnx`.

```sh
dotnet build Kugg.slnx -c Release
dotnet pack src/Kugg.Cli -c Release --no-build -o artifacts
dotnet tool install --tool-path ./artifacts/tools Kugg.Cli --source ./artifacts
./artifacts/tools/kugg --help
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
