Your scope is all repository code, even on a routine change. Read the packaged checklist at `{{skill:review/repository-health}}/checks.md`. Use the repository root in `{{worktree}}`. After inventory, pass the classification JSON to this local scan on standard input.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --scan
```

Use the signals to guide the full review. Reuse relevant results from Tests & scans for the same commit. Then pass the completed review JSON to the scorer on standard input.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --report "{{output}}" --perfect PASS --below CHANGES
```

Only an exact, complete 10/10 passes this assignment. Below 10, propose a minimal fix and a verification for every confirmed issue, including old findings. Let the scorer write both files. If incomplete, report the gap and ASK. Do not select BROADEN for this assignment.
