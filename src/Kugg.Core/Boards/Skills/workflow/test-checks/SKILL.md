---
name: Tests & checks
description: "Run build, test suites, protected-path, secret, and code-health checks and verify zero failures."
icon: gate
models: [sonnet, claude-sonnet-5.5, automatic]
access: read-only
skills: [review/code-health]
---

# Tests & checks — card {{job_id}}, branch `{{branch}}`

Verify that `{{worktree}}` builds cleanly, all required tests pass with zero failures, and no secrets or forbidden changes were introduced.

## Steps
1. Identify the target repository’s build and test commands from its project files, inherited build settings, existing scripts, CI and project instructions. For .NET, inspect the test projects and their runner before choosing the command. Read `{{config}}` for any explicit board requirements.
2. Check `git status --short` (no stray uncommitted changes) and `git diff --name-only {{base}}...HEAD` against any protected paths in `{{config}}`.
   Record the full commit from `git rev-parse HEAD` in the worktree before running checks. Confirm HEAD still matches before reporting the verdict.
3. Classify the diff. When every changed file is non-executable — documentation and text (`*.md`, `*.txt`, `*.adoc`, `docs/**`), images, or `LICENSE`/`CHANGELOG`-style files — and none is a build input (project, solution, props/targets, package manifest, lock file, CI/pipeline file, Dockerfile, script, config the code or build reads, or a file embedded into a build), skip steps 4 and 6: there is nothing to build or test. Record `skipped — docs-only change` for them in the report and list the changed files. When any file is code or a build input, or you are unsure, run everything.
4. Run the build and test commands (e.g. `dotnet test` / Microsoft.Testing.Platform / `npm test` as used by the target repository). Confirm exit code 0 and **zero failed tests** (no red results).
   For each test command, retain its fresh result file or capture its output if the runner only writes to the console. Use the runner’s per-test output for tests covering the card’s criteria. In the report, cite the result path and include the relevant test names and verbatim result lines so the next step can verify them even on another runner.
   When a criterion requires observing a running app, use the repository’s existing integration or end-to-end harness to exercise the action and assert the resulting state through its public interface. Capture the runtime identity with the result: either the harness built and launched this revision in an isolated instance, or the running app reports the matching build revision. Reuse matching CI evidence when available. If the required behavior or instance identity cannot be verified, report the gap and return `FAIL`.
5. Scan `git diff {{base}}...HEAD` for leaked secrets, hardcoded credentials, disabled tests/assertions, or obvious security regressions.
6. Run an advisory code-health check if the repository/skill provides one; note severe new findings.

## Choose outcome
- `DOCS_ONLY` — only when the board offers it: everything `PASS` requires holds and step 3 classified the whole diff as a docs-only change. The board then skips the work that verifies code. When unsure about any file, return `PASS`.
- `PASS` — build and all test commands exit 0 with zero failures (or were skipped for a docs-only change under step 3), no protected path violations, no secrets.
- `FAIL` — a changed or unverified revision, missing results for a required test run, any build error, failed test, protected-path violation, or leaked secret. Include the exact failing command and error output so the builder can fix it immediately.

## Report (`{{output}}`)
```markdown
## Verdict: <PASS|DOCS_ONLY|FAIL>

Tested commit: <full SHA>

## Commands
| Command | Result | Notes |
| --- | --- | --- |
| `<cmd>` | pass/fail | <counts or error> |

## Test evidence
<Result file or captured command output per run, with relevant named test results. For a docs-only skip, list the changed files and reason.>

## Findings
<Exact failure details, or "None.">
```
