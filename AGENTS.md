# Kugg architecture contract

Use [develop-kugg](.agents/skills/develop-kugg/SKILL.md) for Kugg itself.
Start planned work at the [current handoff](docs/spec-delad-server.html#nasta-session).
Factory jobs follow the conventions, build and tests of the repository on the card.

## Develop Kugg directly on main

Work and commit on `main`, including for handoffs between computers. Never
create a side branch or open a pull request for Kugg development. When the
owner asks to push, push directly to `origin/main` with `git push origin main`.
Follow the [pre-push checks](#standalone-build) and verify that the pushed
commit is on `origin/main` so the owner can use `git pull --rebase` on the
other computer. Never force-push.

## Verify the full request

- Track each requested outcome and each promise you make as a separate, observable
  check. Keep the owner's examples, screenshots and later corrections with it.
  When the owner works one item at a time, keep deferred items visible in the
  handoff and respect the current scope.
- Before claiming completion, recommending a push or handing off, reread the
  owner's requests and your commitments. Compare each with direct evidence from
  the result being delivered. Call out any gap before giving a readiness verdict.
  A successful build or a related fix cannot close an unchecked item.
- Ask before narrowing, deferring or substituting any part of the request. If an
  ambiguity affects the outcome, clarify it before acting on that part.
- Verify the task from the user's starting point through the intended result.
  Passing tests alone do not prove the feature works where the user needs it.
- When a change affects existing installations, test the upgrade on a representative
  copy. Check existing boards, customizations, settings, cards and history. If the
  request includes deployment, verify the result on the authorized target.
- Report each requirement as **Verified**, **Remaining** or **Blocked**. Give the
  evidence for each verified result and identify any missing work or blocker.
- Continue all authorized work that can proceed. Never call the request complete
  while any requirement remains unfinished, unverified or blocked.

## Discuss with the owner before deciding

- The owner often brings ideas that are not settled. Treat them as input to explore.
  A question or a thought is never approval. Act only on a clear go-ahead.
- When something is unclear, ask instead of assuming. Ask the few questions that change
  the solution, with a recommendation for each. Look up what the code can answer.
- Explain how the parts fit together and whether the idea is sound before going into
  details. Say plainly when the current design is wrong.
- Keep answers short but complete, in everyday words. Never bury a question in the text.
- During longer discussions end with a brief summary: what is decided, what is open and
  the numbered questions to answer. Do not reopen what is decided without new facts.

## Try to disprove every proposal before showing it

- Before showing the owner any proposal, try to prove it wrong. What does the person
  lose? Does it solve a problem the owner has? Would leaving it alone be better? Does
  it hide something that shows what is possible? Check against the running product.
- If an objection holds, change or drop the proposal and try again. Repeat until no
  objection holds. Only then show it.
- Show only what survived, with the strongest objection and why it failed in one line.
  Leave out dropped ideas. Never pad a list with proposals nobody needs.

## Always restore the owner's environment after testing

- Use an isolated test environment whenever possible. Before any temporary change
  to the owner's setup, record the original settings and running services.
- Always restore what you changed as part of the task, even after a failure or
  interruption, unless the owner explicitly asks to keep the change. Preserve
  user data and any changes the owner made during the test.
- Verify the owner's normal workflow with the original settings. For Kugg, check
  the saved target, server image, data volume and runner. A saved localhost URL
  disables managed Local startup. Follow the [restore checklist](.agents/skills/develop-kugg/SKILL.md#restore-the-owners-environment).
  Report any blocked restoration immediately and leave the task open.

## UI and UX require owner approval

Every visible element must serve a specific user task. Before adding it, state
what the person can do, decide or understand because it is there. Omit anything
without a concrete purpose. Never style read-only information as a selection or
action. Show choices where the person can use them.

Before changing what people see or how they use Kugg, follow the
[screenshot and review process](DESIGN.md#owner-approval). Show the owner the
current screen and the requested reference. Ask before designing. Show the
proposed result and wait for explicit approval before editing the product.
This includes copy, defaults, navigation, interaction and removal. A complaint,
a review request or a passing test does not grant approval.

## Architecture and safety

- YAML, skills and instructions define the workflow. Users can rename, remove, reorder
  or combine steps and members. Keep PR, CI, review and release policy out of the
  engine, schema and loader. Never infer a step's purpose from name, skill or position
  or insert hidden actions.
- Validate references, execution modes, confined paths and protocol integrity.
  Preserve lease ownership, atomic writes, exact source checks and repository policies.
- Derive permissions and tools from declared `access`, `tools` and `skills` metadata. Skills
  never choose a model. Keep boards, skills and editors independent of provider flags. A step
  inherits the job's harness and model by default and may pin a harness and model by ID; adapters
  own how a harness runs. Respect runner choice and existing YAML settings. Keep provider flags
  in adapters. Never prescribe reasoning effort in shipped skills.
- Keep build inputs, Docker context and Aspire working directory under the solution
  root. Shared content lives under `src/Kugg.Core/Boards` in `Skills`, `Guidelines`
  and `Chat/factory`.
- Pair Add, New, Create, Import and Upload with visible Delete for owned items or Remove/Disconnect
  for links in the same view. Preserve external files. Explain effects, allow
  cancellation and require exact workspace and board names for removal. Recheck
  names on the server.
- Live factory jobs, paid agent runs and external writes require authorization.

## Code layout

- Each project groups code by capability in `Features/<Capability>`. Add a `<UseCase>` folder only
  where a capability has distinct use cases, as in `Kugg.Core/Features/Boards/Definitions`. A capability
  that spans projects uses the same name in each, so search `Features/<Capability>` to find all of it.
  Namespaces follow folders.
- `Kugg.Core/Domain` holds the card model that every feature uses. `Infrastructure` holds storage, Git,
  processes, telemetry, hosting and clients. Share code there only when features use the same concept for
  the same reason. Features do not reach into each other's internals.
- Dashboard views keep their JavaScript, CSS and HTML in the feature they belong to. The shared page shell,
  theme and icons live in `Kugg.Dashboard/Infrastructure/Web`. Resource names in the project file stay fixed.
- Name a file after its type and avoid generic names such as `Helpers` or `Models`. A folder must not share
  a type's name, such as `Cards` or `Workflow`, because the namespace would hide the type.
- Tests mirror the production path in every test project, as in
  `tests/Kugg.UnitTests/Features/<Capability>/<Type>Tests.cs`. Shared helpers stay at the project root or
  in `tests/Shared`.
- Board definitions, drafts, connections and `Infrastructure/Home` never reference card execution.
  `ArchitectureTests` checks this.

## Standalone build

**Development.** Work test-first with [unit tests](docs/development.md#run-the-tests) in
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
all. Run exactly that level. Pass it as `KUGG_PUSH_TESTS` and let Git run [pre-push](tools/pre-push)
once per distinct outgoing tree. It builds Release and runs the chosen level in the
CI image with Docker or Podman. Judge regression results from that image, never from the host. Keep the hook current and preserve custom hooks. Never bypass failures,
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
  assessment and stops only for problems the change introduced or made worse.
  Identify the scored commit and report local changes separately.
- **Incidents.** Read [incidents](docs/incidents.md) before simplifying checks or
  removing rules. Record owner-facing faults and caught rule violations there,
  newest first, with cause and prevention.
