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
  <a href="https://github.com/jnormen/kugg/blob/main/docs/getting-started.md#updates">Update</a> ·
  <a href="https://github.com/jnormen/kugg/blob/main/docs/workspace.md">Handbook</a> ·
  <a href="https://github.com/jnormen/kugg/blob/main/docs/development.md">Develop</a>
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

## Installation

You need the [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0) and Docker Desktop or Podman. For coding tasks you also need [Git](https://git-scm.com/downloads) and Claude Code, Codex or GitHub Copilot CLI.

```sh
dotnet tool install -g Kugg.Cli --source "https://jnormen.github.io/kugg/index.json"
```

This works on Windows, macOS and Linux without a GitHub account. Use `update` instead of `install` if you already have Kugg.

## Quick start

Start Docker Desktop or Podman, then open the dashboard. **Demo Workspace** is ready to try.

```sh
kugg dashboard
```

Create a job in the dashboard, or start one from your project directory.

```sh
kugg run "Add pagination to the orders API"
```

You can also type `/factory <your task>` in your agent chat. Run `kugg` to choose which agent CLIs to connect.

| Command | What it does |
| --- | --- |
| `kugg cards` | List active cards. |
| `kugg watch 001` | Follow a card in the terminal. |
| `kugg answer` | Answer a question or ask for changes. |
| `kugg status` | Check the server, cards and agent connections. |
| `kugg update` | Install the latest version. |
| `kugg down` | Stop the local server and keep your boards and cards. |

[All commands and first steps](docs/getting-started.md) · [Build your first board](docs/workspace.md#build-your-first-board-without-git) · [Connect to a team server](docs/getting-started.md#connect-to-a-server)

## Documentation

| Read | To |
| --- | --- |
| [Get started](docs/getting-started.md) | Set up the demo, connect agents, update and connect to a server. |
| [Workspace handbook](docs/workspace.md) | Work with boards, steps, agents and the dashboard. |
| [Server and runners](docs/runners.md) | Run jobs on other computers. |
| [Kugg over MCP](docs/mcp.md) | Use Kugg from an agent chat. |
| [Architecture](docs/architecture.md) | See the parts, how a card runs and how to host the server. |
| [Step reference](docs/factory.schema.yaml) | Look up fields in the YAML. |
| [Develop Kugg](docs/development.md) | Build, test and release Kugg itself. |
| [Incidents](docs/incidents.md) | See past faults and the rules they left behind. |
| [Current plan](docs/spec-delad-server.html#nasta-session) | See what comes next (partly in Swedish). |
