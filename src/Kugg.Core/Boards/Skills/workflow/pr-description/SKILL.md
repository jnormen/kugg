---
name: Pull request description
description: "Turn verified card results into a reviewable change summary."
access: read-only
tools: Read, Grep, Glob
---

# Pull request description

Lead with the user-visible effect and why it was needed. Map the acceptance criteria to the diff, named tests and available reports. Include migration or rollout order when stored data or external contracts change. Explain the rollback path for a risky change.
End with outstanding checks and risks. Distinguish passed, skipped and unverified work. Do not claim CI ran from local test output. Omit private paths, credentials and transcripts. Leave publication to the assigned step.
