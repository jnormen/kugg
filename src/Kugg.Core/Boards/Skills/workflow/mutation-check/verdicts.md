# Mutation verdicts

```mermaid
flowchart TD
    change{Changed code to mutate?}
    change -->|No| empty["PASS · list the files and explain why"]
    change -->|Yes| complete{Measurement completed?}
    complete -->|No| unknown["UNMEASURED · report the command and error"]
    complete -->|Yes| missed{Any non-equivalent fault survived or lacked coverage?}
    missed -->|Yes| fail["FAIL · identify the fault and missing assertion"]
    missed -->|No| pass["PASS · record the measured scope and equivalent faults"]
```
