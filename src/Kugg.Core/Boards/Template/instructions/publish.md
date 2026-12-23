Open the pull request as soon as the change is built and verified. Reviewers then work from the published revision, and someone else can take over from it.

For a hosted repository create a new PR as a draft. Describe the change itself and leave out its draft or review state, since the description stays after the merge. If the host or the plan has no drafts, create an ordinary PR. On rework update the same PR and its summary, and leave its draft state as it is.

Choose the outcome from the latest verification of this exact revision. Use TEXT when Tests & scans reported DOCS_ONLY and Acceptance did not run after it. Otherwise repeat the scope Acceptance chose: ROUTINE, SYSTEMS, or FULL for its PASS. Use FULL when a report is missing, stale or unclear. Do not judge the risk again in this step.
