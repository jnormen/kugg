# Mutation verdicts

```mermaid
flowchart TD
    ready{Complete nonempty risk sample on the tested revision?}
    ready -->|No| unknown["UNMEASURED · explain gaps and partial results"]
    ready -->|Yes| missed{Observable survivor or uncovered fault?}
    missed -->|Yes| fail["FAIL · identify the fault and missing assertion"]
    missed -->|No| pass["PASS · record scope and justify equivalents"]
```
