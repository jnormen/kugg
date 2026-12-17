---
name: Visual proposal
description: "Show the owner the tested result and explain what changed before publication."
icon: ux
access: read-only
---

# Visual proposal

Read {{job_dir}}/spec.md and owner feedback. Establish the full current HEAD and independently inspect
the actual rendered journey and before and after images. Then compare with the latest verification reports.
Check the task, controls, visual hierarchy, all agreed sizes, error recovery and each requested correction.
Resolve stale images after documentation or integration by capturing fresh matching evidence from the current
checkout into new PNGs in {{job_dir}}/previews/. Never change tracked files. Use safe isolated data only.
If the second inspection finds a regression, missing correction or conflicting proof, return CHANGES with
the exact defect and how to reproduce it. If inspection or capture is unavailable, ASK for the missing prerequisite.

For READY, confirm the prior inspections passed and this check is clean on the same revision. Open every
proposed image. Write {{output}} with a short description, the revision, changes since previous feedback,
remaining tradeoffs and the actual images. Include each before and after pair on separate Markdown lines,
with meaningful captions, using the real filenames. Example format:

![Before at phone width](previews/before-390-abc123.png)
![Proposal at phone width](previews/after-390-def456.png)

Start filenames with a letter or digit. Use at most 121 letters, digits, dots, underscores and hyphens
before .png. Keep each file under 8 MiB and each caption within 140 characters. Include every
required size. Do not link remote images, use local machine paths or invent evidence. Never report READY
without the images. Ask for an explicit decision on the displayed revision.
