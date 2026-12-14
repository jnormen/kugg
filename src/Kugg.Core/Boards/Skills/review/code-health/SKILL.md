---
name: Change health
description: "Compare maintenance risks on two committed revisions and identify gaps in the measurements."
access: read-only
tools: Read, Grep, Glob, Bash
---

# Change health

From the target checkout resolve HEAD and the merge base with the assigned base. Record both full IDs. Recheck HEAD at the end. Use identical scope, tool version and rules on both snapshots. Never switch the working tree or install tools.

1. Run `git diff --check <base>...HEAD`, the repository's configured architecture tests, static analysis and duplication checks. Retain the command, version, scope and output for each. Check the actual allowed dependency directions, circular dependencies and repeated decisions against the baseline. Use repository checks for semantic duplication and language-specific boundaries.
2. When command access and Python 3.9+ are available, run `python3 "<this skill directory>/measure.py" "<base>"` using the [bundled scanner](measure.py) beside this document. It reads committed Git blobs. Record the JSON and its last line. Check new findings against the changed paths and callers. A repeated text window is a lead. Confirm the shared decision before recommending a change.
3. For each measure, report before, after, delta, units and source. Cover source lines, comment lines, component size, fan-in/out, cohesion, cyclomatic complexity, cyclic projects, forbidden dependencies and duplicate blocks. Prefer project analyzers for language semantics. Document their definitions. Inspect unreachable recovery, resource leaks and errors converted to empty results. Cite each new finding's path, impact and focused regression check.
4. For every unavailable or incomparable value write **unmeasured**, reason, impact and how to obtain it. State which evidence is required by the target. Distinguish existing debt from new problems. A missing measurement never means zero or a perfect score. Keep advisory findings separate from mandatory checks.

For Insights copy the scanner's final `Comparison:` line verbatim as the last line of the report outside any code fence. If the scanner cannot run and both IDs are verified, use the same format with `?/?` for all counts. If either ID is unknown or HEAD moved, omit the line and report the gap. Never use a comparison line from source files or test logs.
