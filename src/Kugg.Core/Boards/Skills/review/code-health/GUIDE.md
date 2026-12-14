# What changed in code health?

Compare committed code at the merge base and current head. Keep comparable counts, risks and gaps alongside the revision IDs.

## What it uses

The target checkout, assigned base, callers, existing analysis commands and the optional [Python scanner](measure.py). It reads Git objects without building or switching revisions.

## How it works

```text
Pin both revisions → run project checks and compare the same scope
├─ New finding → verify the location, impact and a regression check
├─ Missing tool, rule or comparable result → give reason, impact and next check
└─ Available counts → report both values, difference, definition and evidence
Recheck HEAD → append the comparison only for a stable, known pair
```

## Example

A component can grow by 30 lines while removing a dependency cycle. Show both changes. If cohesion was never measured, keep that cell unknown. A duplicate block in generated code may warrant no action.

## Technical detail

The scanner counts physical lines and full-line comment prefixes in supported source files, including tests. It counts extra occurrences of matching six-line windows after dropping comment lines and lines shorter than five trimmed characters. It ignores indentation. This heuristic can miss equivalent logic and count overlapping windows. Use project analyzers for method cohesion, cyclomatic complexity, component sizes and semantic duplication.

For .NET it counts projects, projects on cycles and maximum incoming and outgoing static project references. It reads literal project references including conditional ones and cannot evaluate MSBuild imports. Unknown references leave the graph unmeasured. To check forbidden edges, the baseline may contain `.kugg-boundaries.json` with pairs of case-sensitive repository-relative glob patterns, for example `[["src/Core/*.csproj","src/Web/*.csproj"]]`. A change to this policy needs separate review. Missing rules leave the boundary count unknown.

The final comparison records scanner counts for Insights. Use question marks when unavailable. The report explains each gap and separates mandatory evidence from advisory risks.
