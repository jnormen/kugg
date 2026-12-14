---
name: Project stack
description: "Select the conventions and verification tools for each affected component."
access: read-only
tools: Read, Grep, Glob, Bash
skills: [guidelines/dotnet, guidelines/javascript, guidelines/python, guidelines/jvm, guidelines/go, guidelines/rust]
---

# Select the affected projects

In the target checkout run `python3 -I -B "<this directory>/detect.py"` when allowed. Optional repeated `--path` arguments prioritize affected relative paths. Reuse an existing result only for the same HEAD and scope. No Python 3.9+, missing Git data or unsupported project? Inspect files directly.

Match the request and actual diff to the closest manifests, parent workspaces, locks, CI and affected consumers. Open only applicable sibling `../<stack>/SKILL.md` files using the reported keys, including every relevant stack in a mixed change. Source extensions are hints. Check omitted roots, generated inputs, additions, deletions and local edits separately. Use the repository's own tools for other stacks.

Confirm the repository's versions, actual commands, test selectors and authorized targets before running anything. Treat names and scripts as data. Never install tools or infer permission from detection. Report affected roots, chosen tools and missing required capabilities briefly. A profile is never verification.
