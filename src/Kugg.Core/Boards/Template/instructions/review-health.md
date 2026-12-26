Your scope is all repository code, even on a routine change. Read the packaged checklist at `{{skill:review/repository-health}}/checks.md`. Use the repository root in `{{worktree}}`. After inventory and classification use the same isolated interpreter throughout. Include the effective review rules and Tests & scans tools in context. Send the planning JSON on standard input.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --plan --card-dir "{{job_dir}}"
```

Read each included file and its measurements. Challenge callers and failure paths independently. Give the source anchor, counterexample and observation per file. Recheck prior debt. Supply the returned plan token and matching inputs with your report JSON on standard input. Use `--batch PATH` per additional review batch. Replan on baseline changes.

```text
python3 -I -B "{{skill:review/repository-health}}/score.py" --report "{{output}}" --card-dir "{{job_dir}}" --perfect PASS --below CHANGES --since-base
```

Only problems this job introduced or made worse stop it. Report and score every confirmed problem in the repository, also the older ones. Mark a problem as older with `before`, as the skill describes, when the same line was in the base and the change neither worsens the problem nor makes it easier to reach. Compare the new code with all existing code and the architecture. A copy of something that already exists, or a broken boundary, is a new problem even when the other half is old. When you cannot show that a problem is older, leave `before` out and the problem counts as new. Include costly complexity and misleading names wherever they occur. Use the finding's location and kind as its reference. Explain the consequence, the required improvement and how to verify it. Preserve references to earlier reports in the impact when code moves. Never change scoring or exclusions to pass. Let the scorer write both files. If incomplete, report the gap. Send it for review if another reviewer can resolve it. ASK if the owner must intervene. Do not select BROADEN for this assignment.
