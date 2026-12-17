# How healthy is this repository?

The reviewer examines all committed source, including unchanged code and tests. The [checklist](checks.md) applies across languages. It uses repository tools and direct reading to confirm actual risks. A useful finding explains a consequence, a minimal fix and how to verify it.

To reuse this reviewer, copy the report command from Dark Factory’s Code Health member. Set the perfect and below-target outcomes to the IDs your step offers.

## Local checks

With Git and Python 3.9+, run [score.py](score.py) from the repository root using `python3 -I -B`. Classify every numbered file. Pass the same commit and groups to `--scan` on standard input, for example `{"commit":"<full SHA>","production":"1-3","tests":"4","other":"5"}`. The [scanner](health_signals.py) reads Git blobs without executing project code or calling a model. The report repeats the scan automatically.

- Repeated blocks match six consecutive retained lines after trimming. Short lines, common comment prefixes and common import statements are filtered. Renamed code may escape detection.
- Warning suppressions and skipped or focused tests are text matches. Verify what actually runs.
- The most edited paths reflect up to 100 available non-merge commits. Shallow history and renames can hide activity.
- Optionally provision `lizard` (tested with 1.26.1) in the runner’s Python environment before a job. Isolated Python ignores user-site packages. For supported files the report shows the share of total cyclomatic complexity in functions scoring at least 15. It highlights functions reaching that threshold, exceeding 60 code lines or taking at least seven parameters.

Each list shows up to five examples. Read all first-party source, including unsupported files. Reuse checks from the same commit within their actual scope. Document manual substitutes for unavailable tools. The reviewer still uses model tokens.

## Decision and result

```text
Pin HEAD, classify tracked files, scan and verify against source
├─ Missing evidence, incomplete coverage or changed revision → unmeasured, request help
└─ All source inspected → calculate the line-weighted score
   ├─ Confirmed risks → report every repair and choose the assigned below-target outcome
   └─ None → 10/10 and the assigned perfect outcome
```

The [scorer](score.py) checks that the reviewer classifies every regular Git file exactly once. It checks revision and source locations. The reviewer is responsible for actual reading and correct classification. Links and external submodule contents are outside the tree. Empty source or more than 64 MiB of unique source blobs requires help.

Each file starts at 10. Minor findings deduct 0.5, severe 1.5 and critical 3. Overlapping method metrics share the highest deduction. Each kind costs at most 4 per file. The floor is 1. The overall and group scores use committed physical lines, with at least one per file. A deduction that would round away caps that score at 9.9. Only a complete review without confirmed findings earns 10.

## Example

A repeated block in two independent tests may need no repair. Two copies of a pricing rule that already disagree warrant a finding with both locations and a regression check.

Two equal-sized files with one severe error in the first have grades of 8.5 and 10. The Markdown summary shows the combined score, file counts and the main concern. The full report records the reviewed commit, evidence, exclusions and fixes. No HTML is produced.
