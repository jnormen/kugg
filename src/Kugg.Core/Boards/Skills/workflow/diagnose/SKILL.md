---
name: Diagnose
description: Reproduce a defect or establish a measurable technical issue before proposing a correction.
icon: bug
models: [sonnet, claude-sonnet-5.5, automatic]
access: read-only
tools: Read, Grep, Glob, Bash
---

# Diagnose

Read `{{card}}`, the intake and classification reports, owner answers, `{{config}}` and the relevant code.
Use the isolated worktree. Keep repository files unchanged. Record the baseline commit and distinguish
observations from hypotheses.

- For each suspected cause, identify a credible alternative, such as a faulty fixture or a different
  owner of the state. Check both explanations against every known observation, including successes.
  Reject a contradiction or state the unverified condition needed to explain it. Never assume that
  condition just to save a theory. Predict what would overturn the leading explanation. Run the
  smallest distinguishing check or inspect decisive evidence. Record both predictions, the actual
  result and which explanation it rules out. If the evidence refutes the report, say so. If causes
  remain indistinguishable, name the missing observation and avoid assigning an unsupported cause.
- For a bug, reproduce the smallest failing case. Capture the trigger, observed result and expected behaviour
  from an existing contract or owner decision. For a failing test, record its case, input, assertion and original
  failure. Use the independent expectation to distinguish a product defect from a faulty test or environment.
  Identify the likely cause and one neighbouring case that must keep working.
- For an issue, document the affected path and demonstrate impact or risk using a reproducible measurement or
  inspection. Record the conditions, current value or finding, and an agreed threshold or observable outcome.
- Use ASK if the problem cannot be confirmed, prerequisites are missing or an expected result needs a decision.
  Name the missing evidence and the smallest useful next action. Never invent a baseline or a target.

Write `{{job_dir}}/spec.md` with the baseline and command or inspection, scope, non-goals, and stable AC-1,
AC-2, … criteria with their verification methods. Include a regression guard and a check for unintended effects.
Keep the assigned report fields consistent with this file. On revision preserve criterion IDs and owner decisions.

Choose OWNER_APPROVAL_REQUIRED for elevated risk, security or data contract changes, or a proposed scope
trade-off. Choose CONFIRMED only for a demonstrated, low-risk problem within the team's authority.
