Your scope is all repository code, even on a routine change. Read the packaged checklist at `{{skill:review/repository-health}}/checks.md`. Use the repository root in `{{worktree}}`. After inventory and classification use the same isolated interpreter throughout. Include the effective review rules and Tests & scans tools in context. Send the planning JSON on standard input.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --plan --card-dir "{{job_dir}}"
```

Read each included file and its measurements. Challenge callers and failure paths independently. Give the source anchor, counterexample and observation per file. Recheck prior debt. Supply the returned plan token and matching inputs with your report JSON on standard input. Use `--batch PATH` per additional review batch. Replan on baseline changes.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --report "{{output}}" --card-dir "{{job_dir}}" --perfect PASS --below CHANGES
```

Only an exact, complete 10/10 passes this assignment. Below 10, hand off every confirmed issue, including existing debt. Include costly complexity and misleading names wherever they occur. Use the finding's location and kind as its reference. Explain the consequence, the required improvement and how to verify it. Preserve references to earlier reports in the impact when code moves. Never change scoring or exclusions to pass. Let the scorer write both files. If incomplete, report the gap and ASK. Do not select BROADEN for this assignment.
