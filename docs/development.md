# Develop Kugg

How to build, run and test Kugg itself, and how releases are made.

## Build from source

Run `dotnet build Kugg.slnx -c Release` from the repository root. To try the CLI directly, use `dotnet run --project src/Kugg.Cli -- --help`.

### Run from a checkout

Run `./start.sh` on macOS or Linux, or `./start.ps1` in PowerShell. This builds the server image from the checkout when needed and starts it with a separate host worker. Pass `dashboard` to open Workspaces and `down` to stop the server. The scripts also accept `stop` alone for compatibility. To run a server with external workers, see [containers](architecture.md#the-server-in-a-container).

## Run the tests

From the solution root, run the complete .NET test selection with the local browser using

    dotnet test --solution Kugg.slnx -c Release --max-parallel-test-modules 1 --fail-skips on

This restores the solution, builds the test dependencies including Aspire and runs unit, regression and browser tests. Smoke is a subset. Solution restores re-evaluate the package graph. NuGet can still cache advisory data. The pre-push hook starts with an empty HTTP cache. The runtime manifest tests also check the resolved YamlDotNet versions independently of the feed.

GitHub Actions runs the .NET tests in Ubuntu containers with the SDK pinned in [build.yml](../.github/workflows/build.yml). To run only the unit tests on the committed tree in a clean container, use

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

The [packaged tests](../tests/Kugg.Browser.Tests/Features/CardExecution/PackagedWorkflowTests.cs) select each scenario independently of the title. They check the handoff and resulting files. The [demo UI tests](../tests/Kugg.Browser.Tests/Features/Boards/Installation/EnterpriseDemoTests.cs) cover the visible question and design approval. For changes to those interactions run the relevant case in the platform browser. A scripted decision cannot evaluate a model's judgement.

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

The [manual stability campaign](../tools/stability/README.md) runs only on request. Use `python3 -B tools/stability/run.py` to exercise concurrent cards, server loss, stale decisions, human approval and competing Git branches in temporary repositories. Add `--live` only for an optional Codex decision probe.

The [manual factory evaluation](../tools/Kugg.Evaluation/README.md) exercises Acceptance, Verify, Test Review, Code Review and a complete local card on synthetic Git repositories. It supports generated counterexamples, offline replay and paired skill comparisons. Use `--compare-skill` to compare matching saved runs or `--blind-skill` to read paired reports without the assignment labels. Run `dotnet run --project tools/Kugg.Evaluation -c Release -- --cases all --template all` for offline controls. Model calls require an explicit live run and a call limit. `--prompts` measures what each template member is told at startup, and `--structure` measures how the code layout affects an agent; both are described in the tool README.

The [pre-push hook](../tools/pre-push) builds Release once for each distinct outgoing tree and always runs the unit tests. It uses the Ubuntu image pinned in [build.yml](../.github/workflows/build.yml), so the result is the same from Windows, macOS and Linux. Start Docker or Podman first. The computer needs no SDK, Python or browser for it. Packages and the test browser are kept in the `kugg-test-cache` volume. It asks which tests to run. `unit` adds nothing, `smoke` adds the smoke tests of both regression projects and `all` runs every .NET, browser and PostgreSQL test that GitHub Actions runs. `KUGG_PUSH_TESTS` answers in advance, for example `KUGG_PUSH_TESTS=all git push`. Without a terminal the default is `smoke`. Missing or skipped unit and smoke cases block the push. GitHub Actions runs full regression on `main`, verifies both installed packages and checks NuGet index generation. Let Git invoke the hook during push. Reserve `./tools/pre-push` for diagnosing the committed HEAD separately.

Install or update the hook on each computer. With the default Git hooks directory and no custom hook, run `install -m 755 tools/pre-push "$(git rev-parse --git-path hooks/pre-push)"` from a POSIX shell. Repeat after changes to the script. If you have a custom hook, integrate the checks there and preserve Git's standard input.

The [tools/](../tools/) directory holds the manual screenshot tools. `Kugg.TestAgent`
is the local stand-in for agents in the automated workflow tests. Documentation diagrams stay as Mermaid source and render
offline in the handbook and HTML plan; no generated diagram files are needed.

## Run it with Aspire

For the [PostgreSQL pilot](architecture.md#postgresql-pilot), set `Storage__Postgres=true` before starting Aspire. It uses a separate factory home and external runners. Leave it unset for normal local file storage.

    aspire run

Aspire starts `Kugg.Server` on http://localhost:5180 (Workspaces, health at `/health` and MCP at `/mcp`).
With Docker or Podman running, Aspire also starts the OpenTelemetry Collector, Prometheus and Grafana.
Open **Factory overview** on the Grafana resource for the built-in dashboard. Use
`Observability__Enabled=false` in the AppHost environment to run with Aspire alone.
See [local setup and dashboard folders](observability.md#local-grafana-and-prometheus).

| What | Where in Aspire |
| --- | --- |
| Follow `tools/call create_card` through `card run`, `step <id>`, `run step <id>` and `invoke_agent <id>`. Runs outside MCP link to the starting request when present | Traces |
| Registered MCP tool names and errors, including tool failures with HTTP 200 | Traces and structured logs |
| `kugg.mcp.calls`, `kugg.mcp.duration`, card and step results, runner availability and queue age, model attempts, durations, tokens and known cost | Metrics |
| Correlated Kugg events with selected fields and error types | Structured logs |

`aspire otel spans kugg` shows the spans in the terminal. Outside Aspire, set
`OTEL_EXPORTER_OTLP_ENDPOINT` on each exporting process. See [Follow a Kugg run](observability.md)
for the CLI container option, privacy limits, Kubernetes labels, Prometheus rules and Grafana.

Point an agent CLI at http://localhost:5180/mcp (see the handbook) to see its calls arrive.

## GitHub Actions

[Build Kugg](https://github.com/jnormen/kugg/actions/workflows/build.yml) builds and tests the solution, including Aspire. Each successful push at the tip of `main` publishes both tools to [GitHub Releases](https://github.com/jnormen/kugg/releases) and updates the [NuGet index](https://jnormen.github.io/kugg/index.json). The version is `0.2.<run number>`.

The release workflow also tests the server image on Linux AMD64 and ARM64 and publishes it as `ghcr.io/jnormen/kugg-server:<version>`. Select the version beside **Kugg** to check which server you reached and where work runs. See [running the container](architecture.md#the-server-in-a-container) for registry access and runner setup.

Open **About Kugg → Release notes** or **Guide → Handbook → Release notes** for published versions. Before releasing Kugg, add a short description of each user-visible Kugg change to [the release notes file](release-notes.txt). Use one line per change, starting with `[new]`, `[improved]` or `[fixed]`. Untagged lines appear under Improvements. The handbook and its search index contain only dated releases.

Release builds embed the version and the UTC day the workflow started. After GitHub publishes the release, Actions archives those lines on `main` with the actual UTC publication date, which can differ across midnight. The bot updates the handbook and clears the text file in one commit. Pull that commit before your next push. If branch rules reject it or another push wins the race, the archive job fails without overwriting newer work. Reconcile only the shipped lines against the release tag before publishing again.

To start a test build, open **Actions → Build Kugg → Run workflow**. Select **Run the full Chrome and WebKit suites** for all browser tests. Manual runs and pull requests only produce temporary build artifacts. The 30-day artifact limit does not apply to releases.
