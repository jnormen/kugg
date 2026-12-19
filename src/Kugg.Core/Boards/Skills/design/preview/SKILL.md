---
name: Visual proposal
description: "Show the latest design and its implementation notes for an explicit decision."
icon: ux
access: read-only
tools: Read, Grep, Glob
---

# Visual proposal

Read {{job_dir}}/ux-brief.md, ux-proposal.md, the latest design reviews and owner comments.
Open every image referenced by the latest proposal. Check the revision, user journey, constraints,
agreed sizes, alternatives and each requested correction. Do not modify the product or the proposal.
Return CHANGES for stale, missing or inconsistent evidence. ASK if access or a decision is missing.

Return READY only when the reviewed proposal is complete and the current images can be displayed.
Write {{output}} with the revision, changes since feedback, remaining tradeoffs, design decisions and
a concise summary of ux-proposal.md. Show the current PNGs on separate Markdown lines. Identify
references and mockups accurately. Use Markdown image syntax with a descriptive caption and the actual
card-relative PNG path. For example, pair “Proposed search at phone width” with
`{{job_dir}}/previews/search-v2-390.png` and omit the job directory prefix in the report.

Use captions up to 140 characters. Each PNG must be under 8 MiB. Start filenames with a letter
or digit and use at most 121 letters, digits, dots, underscores or hyphens before .png.
Never substitute a remote link or local machine path. Ask the owner to approve or give feedback.
A proposal is not evidence that the feature has been implemented.
