# Did the project’s required checks pass?

The project defines its checks through CI, instructions, scripts and runner settings. This skill checks one revision against those requirements and the assignment. It records the results and how the change could fail.

The assignment uses the card’s starting model unless the board specifies a model. With no selection the runner uses its default.

## How it works

```text
Pin HEAD and inspect the complete diff, status and protected paths
├─ Only non-executable docs, images or text outside build inputs → justify skips
└─ Code, build input or uncertainty → inspect fixtures, targets and selections
   ├─ Required target or authorization unclear → ASK before contact
   ├─ Missing membership or unsafe, empty or unverified required selection → FAIL
   └─ Confirmed safe selection → run required checks
                         ↓
Changed HEAD, forbidden change, leak or missing or failed requirement → FAIL
Masked bug or unsupported test correction → FAIL even on a green run
Verified change → DOCS_ONLY if eligible and offered, otherwise assess impact
├─ Elevated executable change and distinct route available → HIGH_RISK
└─ Otherwise → PASS with the risk recorded
```

## Which checks can run?

Inspect setup through teardown before discovery. Start locally in isolation. Verify suite membership, new cases and selector inclusions and exclusions even with inherited or default settings. A Regression selection of 68 out of 80 cases fails if it omits 12 untagged tests. QA Smoke covers fast critical paths. Smoke and Health cannot replace any Regression project or case.

Ask the owner which target and suite are authorized before contacting a deployed service. Production needs separate explicit permission and a confirmed target. Only explicitly selected, bounded read-only Health probes with timeouts are eligible. No customer data, writes, external effects, builds or general tests. A selector including order submission fails before contact. Never broaden it or go live to verify tags.

## What counts as evidence?

Local Git checks in the Python helper inherit only system and user directory settings. They disable terminal prompts and lazy fetching. If required objects are missing, obtain a complete checkout before retrying.

The [revision helper](revision.py) reads `KUGG_WORKTREE` and `KUGG_BASE`. For a branch name it looks at both the fetched `origin` branch and the local one and uses the later merge base. For example, a clone made last week still has last week's `main`, while the job started from the `main` fetched today. It reports the full commit, base, merge base, dirty status, whitespace check and first 32 changed paths. Check the full diff including any omitted paths, inspect local changes and investigate warnings. A help page embedded in a build still needs the build checks. Run the helper again with the original SHA as its argument to detect a changed HEAD. If unavailable, check Git directly.

Require exit zero and zero failures. Keep fresh results or captured output, including named outcomes and assertions, warnings, skips, selectors and discovered versus executed counts. The [result index](results.py) summarizes one UTF-8 JUnit or TRX file up to 16 MiB. The index checks nested suite totals in one traversal. Ordinals identify cases in document order. Always inspect the original. For running apps verify the public action and resulting state on this build. Stop only the verified instance through the harness, confirm cleanup and report any failure separately. A failed cleanup still blocks a pass. A green run against another version proves nothing here.

Compare health from merge base to HEAD, including architecture, dependency cycles and duplication. Report deltas and the final comparison line. Explain missing evidence, impact and next checks. Advisory gaps stay visible.

## Example

A payment retry creates two orders. The same regression must fail before the fix and pass afterwards. Changing the expectation to two or mocking away the retry masks the defect. A corrected fixture needs the independent contract, proof of its original mistake and controls that accept one order and reject duplicates.

After all checks pass, record elevated risk, the affected path and possible duplicate charge, even if only PASS is available. Other elevated risks include access, storage, migrations, concurrency, recovery, public contracts, CI, dependencies, critical test expectations and large or uncertain changes.
