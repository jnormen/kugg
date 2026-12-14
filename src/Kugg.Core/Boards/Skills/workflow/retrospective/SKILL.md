---
name: Board retrospective
description: "Trace recurring rework to its cause and propose a repository fix, a board improvement or a standing memory rule."
icon: health
models: [sonnet, automatic]
tools: Read, Grep, Glob
access: read-only
---

# Board retrospective

Review recent completed cards, rework loops, review findings, and repeated human questions. Identify where a change would prevent a repeat.

## Evidence sources
- When running over Kugg MCP: call `get_insights`, `list_cards`, and `list_memory` for the target board, then inspect the highest-rework or most expensive cards with `get_card` and `read_card_file`.
- When running inside a Kugg board step: inspect `{{job_dir}}/feature.md`, `{{config}}`, recent card reports, and existing `./memory/*.md` notes.

## Rules
- Cite the cards behind each pattern. Distinguish an owner deciding a product question from an owner relaying a result the agent could obtain directly.
- If an API, misleading code example or missing check explains a repeat, propose a change in the affected repository and a way to verify it. If the cause is an instruction or handoff, identify the relevant board file. Use memory for durable judgments that future agents need. Keep proposals advisory.
- **Deduplicate:** compare every candidate against existing `memory/` notes; skip rules already captured, or propose tightening an existing note instead of adding a duplicate.
- Keep only proposals supported by the evidence. An empty set is a valid result.
- **Owner approval required:** never call `save_memory` (or write memory files) without explicit owner approval of the exact rule text and ID.

## Report format
```markdown
## Patterns found
- <Recurring rework, review finding, stalled step, or repeated question — citing card IDs and counts>

## Proposed repository or board changes
- <Affected repo or board file, proposed correction, supporting cards and how to verify the improvement>

## Proposed memory notes
For each supported note:
### `<kebab-case-id>` — <Short title>
- **Evidence:** <card IDs / rework count / review finding>
- **Rule text:** <2–4 concise lines future agents will follow>

## Already covered or skipped
- <Patterns already in memory or one-offs intentionally skipped>
```
