---
name: develop-kugg
description: Implement and verify features or fixes in the Kugg source repository. Use when changing Kugg itself, including its dashboard, engine or embedded factory content.
---

# Develop Kugg

Find the public entry point and an existing test that reaches the reported behaviour.
Use the requested outcome or the incident's reproduction to establish what that test should observe.

For a review, trace each durable value from its production writer to its reader and through restart.
Check whether a test supplies a value that the real caller never writes. Compare limits and deadlines
across the client, server, proxy and storage. Follow a polling cycle with several runners and tabs,
including an idle cycle and a lost response. Label measured results, code observations and estimates
separately. Check the same paths against the factory contract and the shared-server plan.

- **Dashboard.** Start in `tests/Kugg.Browser.Tests/Workflow`. Its browser fixture launches the server built from this checkout in an isolated home. For a state transition, exercise the action and assert what the user sees next. For example, a test of a silent runner needs to observe the already-open view as time passes.
- **Release notes.** For each completed user-visible change, write one short English sentence describing the result for users. Add or update one line in [the release notes file](../../../docs/release-notes.txt). Start it with `[new]`, `[improved]` or `[fixed]` for the appropriate group. Omit internal work and unverified claims. The release workflow publishes the lines in the handbook with a version and date.
- **Runner or workflow protocol.** Trace the operation through its caller in the CLI, MCP or server. Use the custom-board and recovery cases described in the root contract. Treat a failing test that only uses the shipped board as a reason to check whether the defect belongs in that board's YAML or skills.
- **Shipped defaults.** Inspect the member's primary skill, assigned guidelines, column instructions and any Enterprise override. Use the installed-board tests to check the instructions a worker actually receives. For behaviour claims about the model, distinguish a scripted route test from an observed agent run.
- **Reader guides for shipped skills.** When editing a skill under `src/Kugg.Core/Boards/Skills` or `Guidelines`, read its sibling `GUIDE.md` alongside the instructions and any referenced files you change. If the task, inputs, decision conditions, owner questions or results change, update the affected guide text, diagram and example in the same change. Before finishing, walk each changed path using the guide alone and check its answer against the instructions. For example, if a skill now asks the owner where it used to reject a request, the guide should show what triggers the question and what the owner is asked.

Follow the [test scope in AGENTS.md](../../../AGENTS.md#standalone-build). Run focused checks while editing. Before completion run `pwsh -NoProfile -File tools/check-ci.ps1` on the final tree and verify both project summaries and the exit code. This is mandatory basic testing. Ask before additional deep testing. When a fault recurs, look for the misleading example, interface or missing assertion that allowed it to recur.
