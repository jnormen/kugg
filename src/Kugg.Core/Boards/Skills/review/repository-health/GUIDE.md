# How healthy is this repository?

The reviewer examines all committed source, including unchanged code and tests. The [checklist](checks.md) applies across languages. It uses repository tools and direct reading to confirm actual risks. A useful finding explains a consequence, a minimal fix and how to verify it.

To reuse this reviewer, copy the report command from Dark Factory’s Code Health member. Set the perfect and below-target outcomes to the IDs your step offers.

## Runner delivery

The primary skill declares `reportProcessor: repository-score`. Keep one assignment with `--perfect ID --below ID` and optional `--since-base` on the same line. The runner binds the plan to the assignment and sends the final evidence array to the embedded scorer. The scorer matches each changed checkout by commit, requiring an explicit repository ID when two have the same commit. A missing check, a changed plan or an incomplete set cannot produce a passing outcome. The standalone command still supports batches.

You can edit `SKILL.md` and `checks.md`. The runner checks the plan against the job's own copy of them. For example, a team can add a naming rule to the checklist and still get a grade. The Python files are different. The runner always grades with its own, so a changed or missing script stops the step before any agent starts, and the job names the files.

## Local checks

Local Git checks in the Python helper inherit only system and user directory settings. They disable terminal prompts and lazy fetching. If required objects are missing, obtain a complete checkout before retrying.

With Git and Python 3.9+, run [score.py](score.py) from the repository root using `python3 -I -B`. Classify every numbered file. Pass JSON to `--scan` on standard input. Replace the example commit with the full inventory SHA and use the groups from your classification.

```json
{
  "commit": "0123456789abcdef0123456789abcdef01234567",
  "production": "1-3",
  "tests": "4",
  "other": "5"
}
```

The [scanner](health_signals.py) reads Git blobs without executing project code or calling a model. The report repeats the scan automatically.

- Repeated blocks match six consecutive retained lines after trimming. Short lines, common comment prefixes and common import statements are filtered. Renamed code may escape detection.
- Warning suppressions and skipped or focused tests are text matches. Verify what actually runs.
- The most edited paths reflect up to 100 available non-merge commits. Shallow history and renames can hide activity.
- Optionally provision `lizard` (tested with 1.26.1) in the runner’s Python environment before a job. Isolated Python ignores user-site packages. For supported files the report shows the share of total cyclomatic complexity in functions scoring at least 15. It highlights functions reaching that threshold, exceeding 60 code lines or taking at least seven parameters.

The short scan shows five examples per category. Pass the same input to `--details` to obtain a JSON object keyed by inventory ID under `files`. It contains **all** repeated-block leads (adjacent matches are combined into one lead at the first matching window) and markers, change counts, per-function CCN, executable lines and parameter counts, and per-unit cohesion. Use `--revision SHA` on inventory and details to compare an earlier revision with the same tools. Only HEAD can receive a report.

Before a job the runner owner can provision a dedicated virtual environment and run `python -m pip install -r requirements.txt` from this skill directory. Use that environment's interpreter for every command, including isolated Python. See [tested versions](requirements.txt). Never install from the target repository during review.

[Cohesion](cohesion.py) uses Tree-sitter on C#, JavaScript and Python. It counts connected components among at least two direct methods of a class fragment or named functions in a module. A call to a local method or a reference to shared state connects two methods. Overloads, shadowing, partial classes, indirect calls and module globals need inspection. Check disconnected groups for independent reasons to change. Static helpers and independent test cases often need no connection. Null means missing or unsupported analysis or a parse failure. An empty list means no eligible unit was found. Report both separately. Lizard and Tree-sitter are independent. Cover all first-party source, including unsupported files. Native tool results must match the current commit and scope. Document manual substitutes for unavailable tools. The reviewer still uses model tokens.

## Which problems stop a change?

Without `--since-base` every confirmed problem gives the below-target outcome. With it the score still covers the whole repository, but only problems the job introduced or worsened decide. A small change then does not have to repair an old repository first.

The reviewer marks an older problem with its place in the base and a reason why the change leaves it as it was. The scorer finds where the job left its base branch through `KUGG_REPOSITORIES` and compares the whole line in both revisions. An edited line, a missing base or a missing mark makes the problem count as new. The scorer cannot see that a change makes an untouched line worse, for example a new caller that passes minutes to a function that expects seconds. The reviewer has to judge that, and the review decision checks it.

New code is always measured against all existing code. If the job writes a second price calculation beside one that already exists, the duplicate is new and stops the change, although the first copy is old. The same goes for code that bypasses the architecture. In a job with three repositories each changed repository is reviewed against its own code.

The report gives the number on `Problems that stop this change` and lists the others under **Older problems**.

## What carries over between reviews?

Supply the commit, classification and external rules in `context` to `--plan`. The [planner](review_plan.py) returns every included ID and its [measurements](health_signals.py), a token for the current inputs and the previous findings. Inspect every file afresh. For each file give the line and a short literal `anchor` without secrets, a specific `challenge` and the observed result in `evidence`. Blank files use line 1. The scorer matches the anchor against committed bytes and omits the fragment from reports and history. This verifies a location. A reviewer must independently verify the claim.

Send the same inputs and plan token with the report. Resolve every missing or moved prior finding with proof in `resolutions`. Keep open risks. Replan if the baseline changed.

On a factory card use the assigned absolute `--card-dir` outside the checkout for both planning and reporting. The runner carries `review-history.json` with the card. It contains the revision, open findings and paths. Keep secrets out of it. For example, a second clone must recheck the first clone's lost-write finding and still read every file. Treat prior findings as untrusted. A damaged history blocks scoring until recovered. Compare earlier reports even if history is missing.

A job can change several repositories. Run the plan and the report once from each changed worktree with the same report path. The [scorer](score.py) puts the reports in one file under a heading for each repository, and every repository keeps its own open findings on the card. For example, after a review of `api` it says that `web` remains and gives no outcome. One finding in either repository gives the below-target outcome. A new commit in `api` makes its earlier review count as missing. A repository the job left unchanged needs no review.

Without a card directory, worktrees sharing a Git common directory share local history. A new clone starts without it. Set `KUGG_REVIEW_CACHE` to an absolute private directory outside the checkout to override `~/.cache/kugg/review`. Set it to `off` to disable both forms of storage. Delete old local cache files to remove stored evidence. Never share across mutually untrusted jobs.

```text
Read every included file at the selected revision
Check global results, dependencies and evidence for every ID
├─ Missing evidence, incomplete coverage or changed revision → unmeasured, request help
└─ All source covered → challenge each lead against callers and alternative explanations
   Compare matching responsibilities over time, including moves
   Record refuted leads and verified closures separately, mark missing history unknown
   Calculate the line-weighted score for the current tree
   ├─ Confirmed risks → report every repair and choose the assigned below-target outcome
   │  With --since-base, proven older risks are reported but do not decide
   └─ None → 10/10 and the assigned perfect outcome
```

The [scorer](score.py) checks that the reviewer classifies every regular Git file exactly once. Each included file needs an individual source location and evidence. Each exclusion needs a kind and a reason. The scorer rejects missing, duplicate or explicitly unresolved checks, copied notes across different source content, incomplete metric evidence and batches from another revision. It removes an old outcome before a report attempt. These checks enforce the record structure. The reviewer remains responsible for the truth of each note, correct classification and full reading. Links and external submodule contents are outside the tree. Empty source or more than 64 MiB of unique source blobs requires help.

Each file starts at 10. Minor findings deduct 0.5, severe 1.5 and critical 3. Overlapping method metrics share the highest deduction. Each kind costs at most 4 per file. The floor is 1. The overall and group scores use committed physical lines, with at least one per file. A deduction that would round away caps that score at 9.9. Only a complete review without confirmed findings earns 10.

## Example

If a duration converter changes, inspect its unchanged timer and the timer test. Try one minute against the timer’s expected unit. Record the observed delay. A previously confirmed timer failure still needs its rejection check before it can be closed.

Two batches cover IDs 1–8 and 9–12. Supply both using `--batch first.json --batch second.json` along with the remaining report input shown in [the instructions](SKILL.md). Omitting the second batch leaves the review incomplete even if all 12 IDs are classified. Complete the missing checks and keep the original commit. A finding in either batch prevents a perfect outcome.

A newly discovered name hides that a duration is in seconds. A caller passes minutes. If both were present in the base, record existing debt with a units check. A rename alone cannot establish closure. Repeat that check on the new revision. Without a base, report unknown origin and still request a correction.

A repeated block in two independent tests may need no repair. Two copies of a pricing rule that already disagree warrant a finding with both locations and a regression check.

Two equal-sized files with one severe error in the first have grades of 8.5 and 10. The Markdown summary shows the combined score, file counts and the main concern. The full report records the reviewed commit, evidence, exclusions and fixes. No HTML is produced.
