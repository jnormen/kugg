# What changed in code health?

Compare committed code at the merge base and current head. Keep comparable counts, risks and gaps alongside the revision IDs. Give subsequent reviewers tool versions, rules, commands, coverage and changed contracts. For example, identify an unchanged client of a newly changed time unit. Flag uncertain dependencies so that earlier evidence can be checked again.

## What it uses

The target checkout, assigned base, callers, existing analysis commands and the optional [Python scanner](measure.py). It reads Git objects without building or switching revisions. Give the scanner the base branch name. It compares with the later merge base of the fetched and the local branch, so an old local `main` does not add other people's changes.

## How it works

```text
Pin both revisions → check file inventories → run project checks and compare the same scope
├─ New finding → verify the location, impact and a regression check
├─ Missing tool, rule or comparable result → give reason, impact and next check
└─ Available counts → report both values, difference, definition and evidence
Recheck HEAD → append the comparison only for a stable, known pair
```

## Example

A component can grow by 30 lines while removing a dependency cycle. Show both changes. If cohesion was never measured, keep that cell unknown. If a scanner reports three disconnected groups in one fragment, follow the other partial declarations and shared state before drawing a conclusion. A change comparison never certifies complete repository coverage. A duplicate block in generated code may warrant no action.

## Technical detail

Local Git checks in the Python helper inherit only system and user directory settings. They disable terminal prompts and lazy fetching. If required objects are missing, obtain a complete checkout before retrying.

The scanner counts physical lines and full-line comment prefixes in supported source files, including tests. It counts extra occurrences of matching six-line windows after dropping comment lines and lines shorter than five trimmed characters. It ignores indentation. For a window that grows in frequency, newFindings lists every location absent from the previous location set. Moving lines can change these locations. Compare the surrounding code before concluding which copy is new. This heuristic can miss equivalent logic and count overlapping windows. Use project analyzers for method cohesion, cyclomatic complexity, component sizes and semantic duplication. When available, use the repository reviewer’s full per-file details on each SHA to compare function and cohesion measurements. Confirm equal parser versions and separate unsupported files from eligible units with no violations.

For .NET it counts projects, projects on cycles and maximum incoming and outgoing static project references. It reads literal project references including conditional ones and cannot evaluate MSBuild imports. Unknown references leave the graph unmeasured. To check forbidden edges, the baseline may contain `.kugg-boundaries.json` with pairs of case-sensitive repository-relative glob patterns, for example `[["src/Core/*.csproj","src/Web/*.csproj"]]`. A change to this policy needs separate review. Missing rules leave the boundary count unknown.

The final comparison records scanner counts for Insights. Use question marks when unavailable. The report explains each gap and separates mandatory evidence from advisory risks.
