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

> [!WARNING]
> Kugg is under active development and not yet ready for production use. Every build of `main` is published as a release, so behaviour, board definitions and stored data can change or break between versions.

Describe a task in your terminal or agent chat. Kugg creates a card, runs the steps your board defines and asks for input when a decision needs you. Follow the work in the dashboard, inspect the diff and read the agents’ reports on the same card.

A **workspace** groups repositories, boards and jobs. Try the demo board, build your own in the editor or define it in YAML. The CLI includes the dashboard, a local worker and an MCP bridge for Claude Code, GitHub Copilot CLI and Codex.

<a href="docs/screenshots/board.png">
  <picture>
    <source media="(prefers-reduced-motion: reduce)" srcset="docs/screenshots/board.png">
    <img src="docs/screenshots/board-flow.svg" alt="Cards move through the Kugg demo board. After an answer, card #001 returns from Needs you to Build &amp; test.">
  </picture>
</a>

[Start a card](docs/workspace.md#start-a-job) · [Follow work across boards](docs/workspace.md#enterprise-demo) · [Answer a question](docs/workspace.md#ask-an-agent-before-you-answer) · [Build your first board](docs/workspace.md#build-your-first-board-without-git) · [GitHub Factory](docs/workspace.md#github-factory)

## Installation

Install Kugg globally from the GitHub-hosted NuGet feed with the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0).

```sh
dotnet tool install -g Kugg.Cli --source "https://jnormen.github.io/kugg/index.json"
```

Run `kugg` to get started on Windows, macOS or Linux. No GitHub account or local clone is required.

Already have Kugg? Replace `install` with `update` to switch an existing installation to the GitHub build.

## Quick start

Start Docker Desktop or Podman first. In local mode the dashboard command starts a server container on localhost and a separate runner on your machine. The installed CLI pulls the matching server version from GHCR when needed.

**Existing installations** use a new persistent volume for the container. Your native workspaces stay in their original folder. They are not imported automatically. See [server storage and native access](docs/architecture.md#the-server-in-a-container).

```sh
kugg dashboard
```

**Demo Workspace** uses the **Enterprise** template with four linked boards. An untouched demo from a previous installation upgrades automatically. To switch a customized demo, choose **Settings → Overview → Edit workspace → Inherit template updates → Enterprise**, confirm the replacement and save. **Orchestrator** routes bugs and issues to **Bug Factory** and planned screens to **UX Factory**. Service work, including MCP tools and REST APIs, goes to **Dark Factory**. Intake asks when the scope is unclear. After UX approval, the same card goes to Dark Factory for planning, build and test, publication, independent review and merge. Clear low-risk work can go straight to Build. Choose **Jobs** to start a card or **Boards** to see the workflow. Open **Settings → Overview** to manage repositories and edit boards.

Choose **New workspace → Start with → Enterprise template · 4 boards** for an independent copy of the demo workflow. Check **Inherit template updates** if you want Kugg to replace inherited board definitions when the template changes. You can turn updates off for individual boards in **Edit workspace**. See the [enterprise demo guide](docs/workspace.md#enterprise-demo) for example requests and handoffs.

To [build your own board](docs/workspace.md#build-your-first-board-without-git), choose **Settings → Boards → New board**. Start with one step and its end states. Leave **Repository** at **None** for a report or design proposal. Name a result, select it as an input on the next step and connect the route. Preview with **Test a job**, then **Publish**.

**GitHub Factory** is an optional single board for a trusted GitHub repository. Its six steps are three agent steps and three GitHub actions: open a checked change, merge it and watch the checks after merge. Automatic merge requires separate authorization and strict branch protection. [Configure your personal runner](docs/runners.md#enable-the-github-pull-request-action) first.

**Dark Factory**, **Bug Factory** and **UX Factory** also work as standalone templates. Prepare checks a specification before implementation. UX Factory drafts mockups using project rules. Request revisions or approve the design, even with automatic checkpoints. Standalone UX ends with the approved brief and images.

For a factory that belongs to one checkout, choose **New workspace → Storage → Repo · create in a Git repository** and enter its root folder. Kugg saves the definitions in `.kugg/workspaces/<id>/`. After cloning, choose **Repo · open existing workspace** and enter that workspace folder. Kugg remembers your choice locally and never scans other repositories. [See workspace storage and modes](docs/workspace.md#workspaces-own-the-boards).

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
| `kugg lint <workspace-folder>` | Check [workspace YAML](docs/workspace.md#what-do-i-configure-in-yaml) without publishing. Accepts a workspace folder, `workspace.yaml`, a repo root with `.kugg/workspaces`, or a standalone agent folder or `agent.yaml`. |
| `kugg status` | Check the server, active cards and agent connections. |
| `kugg init` | Choose which agent CLIs to connect to MCP and `/factory`, or connect them again. Name them with `--cli claude` or `--cli all`. Disconnect with `--remove claude`. Use `--no-start` for offline setup. |
| `kugg checkout` | Show the repository identity, branch and user for this project. Use `--register` to make it available to the selected personal runner. |
| `kugg skillspector install` | Install the optional static [skill scanner](docs/workspace.md#check-a-skill) on the local dashboard host. Use `kugg skillspector check` or `kugg skillspector remove` to verify or remove it. |
| `kugg skillopt install` | Install the optional SkillOpt tool in a private Python environment. Use `kugg skillopt check` to check PyPI. |
| `kugg down` | Stop the local server and keep your boards and cards. |

On **New job**, **Create job** puts a card in the board’s configured entry column. Use **Copy CLI command** on a waiting card to start it from an agent CLI. The [MCP guide](docs/mcp.md) explains how live progress and questions appear in chat.

> **Local use** · Keep the local server on localhost. Use `kugg dashboard` to sign in to a CLI-managed container. A [protected pilot](docs/architecture.md#private-aks-ingress) requires a private TLS ingress, an identity provider and [workspace grants](docs/architecture.md#shared-access). Configure grants before upgrading a shared server.

## Standalone agents

Open **Agents** in a workspace to write an `AGENT.md`, pick a model and CLI, and run it locally or on a team runner. Schedules are opt-in and need a running server. **Insights → Optimize** uses matching factory cards and evaluation feedback by default. Choose SkillOpt only for optional CLI session analysis. Review proposals in **Agents → History** and apply the ones you want. [Agent YAML, scheduling and session privacy](docs/workspace.md#standalone-agents).

## Updates

The global `kugg` command checks [GitHub Releases](https://github.com/jnormen/kugg/releases/latest) on interactive startup. It verifies and installs a newer version automatically. After an update, run `kugg` again. If installation fails, the shell displays the error and continues on its running version. Use `kugg update` to retry.

Use `kugg update --check` to check manually or `kugg update` to install now. Set `KUGG_NUGET_FEED=off` to disable automatic checks. See [update sources](docs/architecture.md#update-sources) for other options.

To require a checksum obtained independently of the release or feed, set `KUGG_CLI_SHA256` for the CLI and `KUGG_RUNNER_SHA256` for a separately installed runner. Use each exact package's 64 hexadecimal digits. A mismatch blocks installation of that package. Change the pins before installing another version.

## GitHub Actions

[Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml) builds and tests the solution, including Aspire. Each successful push at the tip of `main` publishes both tools to [GitHub Releases](https://github.com/jnormen/kugg/releases) and updates the [NuGet index](https://jnormen.github.io/kugg/index.json). The version is `0.2.<run number>`.

The release workflow also tests the server image on Linux AMD64 and ARM64 and publishes it as `ghcr.io/jnormen/kugg-server:<version>`. Select the version beside **Kugg** to check which server you reached and where work runs. See [running the container](docs/architecture.md#the-server-in-a-container) for registry access and runner setup.

Open **About Kugg → Release notes** or **Guide → Handbook → Release notes** for published versions. Before releasing Kugg, add a short description of each user-visible Kugg change to [the release notes file](docs/release-notes.txt). Use one line per change, starting with `[new]`, `[improved]` or `[fixed]`. Untagged lines appear under Improvements. The handbook and its search index contain only dated releases.

Release builds embed the version and the UTC day the workflow started. After GitHub publishes the release, Actions archives those lines on `main` with the actual UTC publication date, which can differ across midnight. The bot updates the handbook and clears the text file in one commit. Pull that commit before your next push. If branch rules reject it or another push wins the race, the archive job fails without overwriting newer work. Reconcile only the shipped lines against the release tag before publishing again.

To start a test build, open **Actions → Build Kugg → Run workflow**. Select **Run the full Chrome and WebKit suites** for all browser tests. Manual runs and pull requests only produce temporary build artifacts. The 30-day artifact limit does not apply to releases.

## Build from source

Run `dotnet build Kugg.slnx -c Release` from the repository root. To try the CLI directly, use `dotnet run --project src/Kugg.Cli -- --help`.

### Run from a checkout

Run `./start.sh` on macOS or Linux, or `./start.ps1` in PowerShell. This builds the server image from the checkout when needed and starts it with a separate host worker. Pass `dashboard` to open Workspaces and `down` to stop the server. The scripts also accept `stop` alone for compatibility. To run a server with external workers, see [containers](docs/architecture.md#the-server-in-a-container).

### Connect to a server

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

For a trusted pilot, see [private AKS ingress](docs/architecture.md#private-aks-ingress).
Shared access requires an identity provider. Jobs need a matching [runner](docs/runners.md).
Use **Runners** to see connected computers. For a stopped or failed personal card,
choose **Resume in CLI** to [continue on another computer](docs/workspace.md#continue-on-another-computer). For manual selection use **Resume… → Advanced options → Resume on**.
To resume unfinished code, pair your personal runners with `kugg recovery` before starting work. [How it works](docs/workspace.md#how-it-works) shows where code lives and what survives a lost laptop. Only the last saved draft can travel.

When changing the MCP target with `kugg init`, review the result for each client. Kugg leaves a Codex or Copilot entry with server-specific credentials unchanged if the destination changes. Configure credentials separately for the new target. If an older personal runner has no version marker, ordinary commands still work. To replace it, disable the personal runner with `kugg server`, let active steps finish and enable it again.

### Packaged skills

Open **Guide → Handbook** in Kugg. Start with **Set up a board** or compare **Enterprise** and **Dark Factory**. Each topic has a shareable HTML address under `/guide/wiki/`. **Reference** holds the field definitions and YAML examples.

Open **Handbook → Skill guides** to search the shipped skills by task, decision or ID. For the active copy on your board, open **Skills → select a skill → Guide**. You can also browse the [reader guides by task](docs/skills.md).

The [board sources](src/Kugg.Core/Boards/) include global skills in `Skills/`, editable workspace defaults in `Guidelines/` and the chat launcher in `Chat/factory/`. Kugg.Core embeds these files directly, including companion documents. No external plugin is needed. The factory uses stable skill IDs so custom boards and overrides keep working.

Global updates refresh managed `/factory` files and align an installed standalone runner. Use `kugg init --refresh-skills` to refresh installed copies without changing MCP settings. Local edits with receipts stay in place. If only the guide has a valid receipt and the launcher has none, Kugg backs up the old launcher before upgrading it. Explicit `kugg init` backs up unrecognized or locally edited launcher files beside the originals before replacing them. The interactive shell accepts both `init` and `kugg init`. Reopen the agent session. Check any project-local `/factory` overrides separately. Existing local workspace customizations are preserved. The sample health check uses the target repository's own lint and analysis tools when available.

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

From the solution root, run the complete .NET test selection with the local browser using

    dotnet test --solution Kugg.slnx -c Release --max-parallel-test-modules 1 --fail-skips on

This restores the solution, builds the test dependencies including Aspire and runs unit, regression and browser tests. Smoke is a subset. Solution restores re-evaluate the package graph. NuGet can still cache advisory data. The pre-push hook starts with an empty HTTP cache. The runtime manifest tests also check the resolved YamlDotNet versions independently of the feed.

GitHub Actions runs the .NET tests in Ubuntu containers with the SDK pinned in [build.yml](.github/workflows/build.yml). To run only the unit tests on the committed tree in a clean container, use

    image=$(awk '/image: mcr.microsoft.com\/dotnet\/sdk:/ {print $2; exit}' .github/workflows/build.yml)
    git archive HEAD | docker run --rm -i -w /src "$image" bash -ec '
      tar xf -
      dotnet test --project tests/Kugg.UnitTests -c Release --minimum-expected-tests 200 --fail-skips on
    '

For native development install a stable .NET 11.0 SDK (11.0.100 or later), PowerShell 7, Git and Python 3.9+ (available as `python3`). The test fixture chooses one browser for your computer.

| System | Browser | Setup |
| --- | --- | --- |
| macOS | Playwright WebKit | Run the two commands below once and after WebKit version changes |
| Windows and Linux | Chromium via Google Chrome | Install stable Chrome |

On macOS, Playwright caches its own WebKit build. Your installed Safari stays unchanged.

    dotnet build Kugg.slnx -c Release
    pwsh -NoProfile -File tests/Kugg.Browser.Tests/bin/Release/net11.0/playwright.ps1 install webkit

Tests come in three levels. Every test carries a `Category` trait.

| Level | Where | Category | Typical time |
| --- | --- | --- | --- |
| Unit | `tests/Kugg.UnitTests`: no Git, process, server or network | `Unit` | seconds |
| Smoke | One fast regression test or more for each main feature | `Smoke` | under two minutes |
| Regression | `tests/Kugg.Tests` (Git, servers, runners, storage) and `tests/Kugg.Browser.Tests` (UI) | `Regression` | minutes |

Develop with unit tests first (`dotnet test --project tests/Kugg.UnitTests -c Release`). Add a regression test when the behaviour crosses Git, processes, storage, HTTP or the browser. Run the smoke level with `--filter-trait Category=Smoke` on each regression project.

For a focused regression check, choose the test that exercises the affected boundary. For example, run one of these commands from the solution root.

    dotnet test --project tests/Kugg.Tests -c Release --minimum-expected-tests 1 --filter-query '/Kugg.Tests/*/SharedBoardTests/*'
    dotnet test --project tests/Kugg.Browser.Tests -c Release --minimum-expected-tests 1 --filter-query '/Kugg.Browser.Tests/*/WorkspaceNavigationTests/DiffSupportsReviewNavigation'

The first checks boards shared by a workspace, their checkouts and card stores. The second runs the diff interaction in the platform browser. Both use local fixtures. Use a provider double for integration work. Live acceptance runs and actual provider writes require separate authorization.

For a change to shared delivery instructions, check both installed editions. Run the affected packaged workflows after the last edit. These eight HTTP integration cases use the packaged server, a local Git repository and a scripted CLI. They share the browser test project but need no browser installation.

    dotnet test --project tests/Kugg.Tests -c Release --minimum-expected-tests 5 --filter-query '/Kugg.Tests/*/SharedBoardTests/EnterpriseCopyIsEditableAndItsHandoffsSurviveReload' '/Kugg.Tests/*/SharedBoardTests/SpecialistTemplatesHaveTheirOwnIntakeAndDestination' '/Kugg.Tests/*/FactoryEvaluationTests/DisabledMutationIsUnmeasuredAndNeverAssigned'
    dotnet test --project tests/Kugg.Browser.Tests -c Release --minimum-expected-tests 8 --filter-trait Category=PackagedWorkflow

The [packaged tests](tests/Kugg.Browser.Tests/Features/CardExecution/PackagedWorkflowTests.cs) select each scenario independently of the title. They check the handoff and resulting files. The [demo UI tests](tests/Kugg.Browser.Tests/Features/Boards/Installation/EnterpriseDemoTests.cs) cover the visible question and design approval. For changes to those interactions run the relevant case in the platform browser. A scripted decision cannot evaluate a model's judgement.

During development, run the focused checks for the behaviour you changed and other views or templates that rely on it. Reuse passing results while the inputs are unchanged. Committing requires no separate run. For an explicit local reproduction of the standard CI selection use `pwsh -NoProfile -File tools/check-ci.ps1`.
In GitHub Actions the full regression runs on three computers at once: the `build` job has the unit and regression projects, and the two `Chrome` jobs share the browser project. Each **Run the tests** step calls `tools/check-ci.ps1 -Suite` with `Core`, `BrowserWork` or `BrowserRest`. `BrowserRest` runs everything `BrowserWork` leaves out, so a new test never needs to be added to a list. If one half grows much slower than the other, move a namespace between them in the script.
The log lists the slowest tests, and the run summary shows timings.

The unit and regression projects exercise reading, moving and replacing files held by another reader or editor. CI fails on skipped tests.

The .NET test project also runs offline Python suites for change health and the packaged skill helpers. They verify the tools shipped with Kugg. A factory uses the test commands of the repository on its card.

The offline helper and release note suites require Python 3. Each suite must run at least one test with no skips, locally and in CI. To repeat these checks after a Release build, run

    dotnet test --project tests/Kugg.Tests -c Release --no-build --filter-method Kugg.Tests.FactoryArchitectureTests.PackagedHelpersPassTheirOfflineControls --minimum-expected-tests 7 --fail-skips on

Smoke includes restart and reassignment, both forms of skill assignment and local packaging. The package test packs the current binaries, installs both tools under a temporary directory, checks the CLI version, registers a disposable repository and generates the NuGet index. GitHub Actions also checks the other browser, PostgreSQL recovery and native Linux images, then publishes to external services. Local tests cannot verify a future registry upload.

On macOS the script resolves Apple's Git launcher once for the test process. It uses eight test threads on Macs with at least 16 logical processors and on Linux with at least eight. The test projects still run in sequence.

For a single CI run that includes the full browser suite, run `pwsh -NoProfile -File tools/check-ci.ps1 -FullBrowserTests`.

You can also run the full solution locally with

    pwsh -NoProfile -File tools/check-kugg.ps1

Use `-BrowserOnly` for the full browser project or `-BrowserSmoke` for the browser tests marked `Category=Smoke`: startup, creating and finding jobs, a card's path through the factory, a full delivery, recovery, board editing, live updates, agents, harnesses, connections, repositories, insights, skills and the handbook.

GitHub Actions runs the full suite in Playwright’s Chrome for Testing, also on pull requests. Publishing from `main` requires it and the WebKit smoke tests. Both browsers run in Ubuntu containers. Version tags and manual full runs exercise both complete browser suites.

CI also runs the storage regression tests against both files and a disposable PostgreSQL container before publishing. To exercise both stores locally with Docker, run `pwsh -NoProfile -File tools/check-postgres.ps1 -Runtime docker`.

Kugg's own test suite exercises Enterprise, Dark Factory and a custom board with scripted workers on local servers. It checks recovery, duplicate and late reports, step routing and recorded costs. No agent CLI, provider or real pull request is involved. The default schedule uses seed 20261214. To explore ten consecutive seeds after a Release build, run

    KUGG_RESILIENCE_SEED=1 KUGG_RESILIENCE_ROUNDS=10 dotnet test --solution Kugg.slnx -c Release --no-build -- --filter-class Kugg.Tests.Features.CardExecution.FactoryResilienceTests --filter-class Kugg.Tests.Features.CardExecution.EnterpriseBranchTests

Use the seed printed on failure and one round to replay the generated choices. The seed controls the scenario, while the operating system schedules competing requests. The round limit is 100. The separate storage outage cases run with `RunnerQueueTests` in the full suite.

The [manual stability campaign](tools/stability/README.md) runs only on request. Use `python3 -B tools/stability/run.py` to exercise concurrent cards, server loss, stale decisions, human approval and competing Git branches in temporary repositories. Add `--live` only for an optional Codex decision probe.

The [manual factory evaluation](tools/Kugg.Evaluation/README.md) exercises Acceptance, Verify, Test Review, Code Review and a complete local card on synthetic Git repositories. It supports generated counterexamples, offline replay and paired skill comparisons. Use `--compare-skill` to compare matching saved runs or `--blind-skill` to read paired reports without the assignment labels. Run `dotnet run --project tools/Kugg.Evaluation -c Release -- --cases all --template all` for offline controls. Model calls require an explicit live run and a call limit. `--prompts` measures what each template member is told at startup, and `--structure` measures how the code layout affects an agent; both are described in the tool README.

The [pre-push hook](tools/pre-push) builds Release once for each distinct outgoing tree and always runs the unit tests. It uses the Ubuntu image pinned in [build.yml](.github/workflows/build.yml), so the result is the same from Windows, macOS and Linux. Start Docker or Podman first. The computer needs no SDK, Python or browser for it. Packages and the test browser are kept in the `kugg-test-cache` volume. It asks which tests to run. `unit` adds nothing, `smoke` adds the smoke tests of both regression projects and `all` runs every .NET, browser and PostgreSQL test that GitHub Actions runs. `KUGG_PUSH_TESTS` answers in advance, for example `KUGG_PUSH_TESTS=all git push`. Without a terminal the default is `smoke`. Missing or skipped unit and smoke cases block the push. GitHub Actions runs full regression on `main`, verifies both installed packages and checks NuGet index generation. Let Git invoke the hook during push. Reserve `./tools/pre-push` for diagnosing the committed HEAD separately.

Install or update the hook on each computer. With the default Git hooks directory and no custom hook, run `install -m 755 tools/pre-push "$(git rev-parse --git-path hooks/pre-push)"` from a POSIX shell. Repeat after changes to the script. If you have a custom hook, integrate the checks there and preserve Git's standard input.

The [tools/](tools/) directory holds the manual screenshot tools. `Kugg.TestAgent`
is the local stand-in for agents in the automated workflow tests. Documentation diagrams stay as Mermaid source and render
offline in the handbook and HTML plan; no generated diagram files are needed.

## Run it with Aspire

For the [PostgreSQL pilot](docs/architecture.md#postgresql-pilot), set `Storage__Postgres=true` before starting Aspire. It uses a separate factory home and external runners. Leave it unset for normal local file storage.

    aspire run

Aspire starts `Kugg.Server` on http://localhost:5180 (Workspaces, health at `/health` and MCP at `/mcp`).
With Docker or Podman running, Aspire also starts the OpenTelemetry Collector, Prometheus and Grafana.
Open **Factory overview** on the Grafana resource for the built-in dashboard. Use
`Observability__Enabled=false` in the AppHost environment to run with Aspire alone.
See [local setup and dashboard folders](docs/observability.md#local-grafana-and-prometheus).

| What | Where in Aspire |
| --- | --- |
| Follow `tools/call create_card` through `card run`, `step <id>`, `run step <id>` and `invoke_agent <id>`. Runs outside MCP link to the starting request when present | Traces |
| Registered MCP tool names and errors, including tool failures with HTTP 200 | Traces and structured logs |
| `kugg.mcp.calls`, `kugg.mcp.duration`, card and step results, runner availability and queue age, model attempts, durations, tokens and known cost | Metrics |
| Correlated Kugg events with selected fields and error types | Structured logs |

`aspire otel spans kugg` shows the spans in the terminal. Outside Aspire, set
`OTEL_EXPORTER_OTLP_ENDPOINT` on each exporting process. See [Follow a Kugg run](docs/observability.md)
for the CLI container option, privacy limits, Kubernetes labels, Prometheus rules and Grafana.

Point an agent CLI at http://localhost:5180/mcp (see the handbook) to see its calls arrive.

## Documentation

- [Architecture](docs/architecture.md) covers the parts, who talks to whom in which protocol, a card from start to end in diagrams, and how to run a server with external workers.
- [Workspace handbook](docs/workspace.md): boards, steps, agents, routes and the dashboard.
- [Choose job triggers](docs/workspace.md#manage-workspace-triggers) for Dashboard and CLI / MCP starts, or preview matching Jira and Azure DevOps items.
- [Step reference](docs/factory.schema.yaml): workspace resources and the fields of a step.
- [Incidents](docs/incidents.md): faults that happened, their causes and the rules they left behind.
- [Kugg over MCP](docs/mcp.md): the tools, how a card runs when a CLI starts it, and what MCP can and cannot push.
- [Server and runners](docs/runners.md): a server that keeps the cards, and runners that do their work on the machines that have the repositories.
- [Current handoff and open questions](docs/spec-delad-server.html#nasta-session), [next steps](docs/spec-delad-server.html#kvar), [target architecture](docs/spec-delad-server.html#mal) and [acceptance checks](docs/spec-delad-server.html#prov) (Swedish).
