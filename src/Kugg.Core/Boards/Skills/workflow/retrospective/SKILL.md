---
name: Board retrospective
description: "Reviews finished cards, rework loops, and insights to propose concise standing rules for the board's Memory."
icon: health
models: [sonnet, automatic]
tools: Read, Grep, Glob
access: read-only
---

# Board retrospective

Review recent completed cards, rework loops, review findings, and repeated human questions on a board, then propose a small set of concrete standing rules for the board's `memory/` folder.

## Evidence sources
- When running over Kugg MCP: call `get_insights`, `list_cards`, and `list_memory` for the target board, then inspect the highest-rework or most expensive cards with `get_card` and `read_card_file`.
- When running inside a Kugg board step: inspect `{{job_dir}}/feature.md`, `{{config}}`, recent card reports, and existing `./memory/*.md` notes.

## Rules
- **Evidence first:** propose a memory rule only when supported by concrete card IDs, rework counts, or repeated review/escalation patterns — never invent generic best-practice advice.
- **Deduplicate:** compare every candidate against existing `memory/` notes; skip rules already captured, or propose tightening an existing note instead of adding a duplicate.
- **Keep it small and durable:** propose at most 2–5 short, actionable rules that future agents on this board can actually apply (avoid one-off bug fixes).
- **Owner approval required:** never call `save_memory` (or write memory files) without explicit owner approval of the exact rule text and ID.

## Report format
```markdown
## Patterns found
- <Recurring rework, review finding, stalled step, or repeated question — citing card IDs and counts>

## Proposed memory notes
For each candidate (2–5 max):
### `<kebab-case-id>` — <Short title>
- **Evidence:** <card IDs / rework count / review finding>
- **Rule text:** <2–4 concise lines future agents will follow>

## Already covered or skipped
- <Patterns already in memory or one-offs intentionally skipped>
```
