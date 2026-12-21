# Kugg architecture contract

Use [develop-kugg](.agents/skills/develop-kugg/SKILL.md) for Kugg itself.
Start planned work at the [current handoff](docs/spec-delad-server.html#nasta-session).
Factory jobs follow the conventions, build and tests of the repository on the card.

## Architecture and safety

- YAML, skills and instructions define the workflow. Users can rename, remove, reorder
  or combine steps and members. Keep PR, CI, review and release policy out of the
  engine, schema and loader. Never infer a step's purpose from name, skill or position
  or insert hidden actions.
- Validate references, execution modes, confined paths and protocol integrity.
  Preserve lease ownership, atomic writes, exact source checks and repository policies.
- Derive permissions and tools from declared `access`, `tools`, `model`/`models` and
  `skills` metadata. Keep boards, steps, skills and editors independent of CLI and
  provider. Respect runner choice and existing YAML settings. Keep provider flags
  in adapters. Never prescribe reasoning effort in shipped skills.
- Keep build inputs, Docker context and Aspire working directory under the solution
  root. Shared content lives under `src/Kugg.Core/Boards` in `Skills`, `Guidelines`
  and `Chat/factory`.
- Pair Add, New, Create, Import and Upload with visible Delete for owned items or Remove/Disconnect
  for links in the same view. Preserve external files. Explain effects, allow
  cancellation and require exact workspace and board names for removal. Recheck
  names on the server.
- Live factory jobs, paid agent runs and external writes require authorization.

## Standalone build

**Development.** Work test-first with [unit tests](README.md#run-the-tests) in
`tests/Kugg.UnitTests`: no Git, process, server or network, seconds per run. Start with
a failing test, then verify the fix and a healthy case. Add a regression test in
`tests/Kugg.Tests` or `tests/Kugg.Browser.Tests` only when the behaviour crosses those
boundaries. Tests follow Arrange, Act, Assert with `sut`, and every test has a
`Category` of `Unit` or `Regression`; broad, fast regression tests also carry `Smoke`. Check affected consumers, including shared views and installed template variants.
Let targeted tests build what they need. Run one test command at a time, including
across WSL. For documentation alone check the diff and links.

**Commit.** Reuse results while inputs are unchanged. No extra build or tests for
commit. Diagnose failures before retrying and reproduce intermittent faults under
their original conditions.

**Push.** Before each push ask the owner which level to run: unit, smoke or
regression. Pass it as `KUGG_PUSH_TESTS` and let Git run [pre-push](tools/pre-push)
once per distinct outgoing tree. It builds Release in a clean directory and runs the
chosen level with `--no-build`. Keep the hook current and preserve custom hooks. Never bypass failures,
run the hook twice or add local CI as a second gate.

**Regression.** [GitHub Actions](.github/workflows/build.yml) owns full regression
on main, platform checks, Python helpers and package verification. Preserve release
gates. Verify workflow changes on the affected runner OS. Report remote CI status
separately from local smoke. Full local suites, extra browsers and real acceptance
campaigns require an explicit request.

## Checks by area

- **Engine, schema and routing.** Use independent fixtures for fresh execution and recovery with arbitrary
  names, custom skills and reordered or combined work without template PR assumptions.
  Update the handbook for protocol changes.
- **Templates and shipped skills.** Keep assignments, destinations and approvals on the board.
  Check installed prompts and routing separately from scripted agent decisions.
  Avoid coupling tests to incidental wording, order or layout. Check skill reuse on
  another board and update the [sibling GUIDE.md](docs/workspace.md#document-a-reusable-skill).
  For changed embedded content check `FactoryArchitectureTests` and consuming boards.
- **UI.** Test interactions and rendering in a browser. For management changes cover
  creation, cancellation, rejection and removal, including narrow layouts.
- **Code Health.** Use [Repository Code Health](src/Kugg.Core/Boards/Skills/review/repository-health/SKILL.md)
  only on request or when the board requires it. The shipped Review requires a full
  assessment and 10/10. Identify the scored commit and report local changes separately.
- **Incidents.** Read [incidents](docs/incidents.md) before simplifying checks or
  removing rules. Record owner-facing faults and caught rule violations there,
  newest first, with cause and prevention.
