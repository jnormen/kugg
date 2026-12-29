---
name: Observability review
description: "Trace a failed operation from an operator’s first symptom to the responsible step."
access: read-only
tools: Read, Grep, Glob
---

# Observability review

Follow a request through handoffs, retries and completion. Choose one plausible failure and use the [signal checklist](signal-bars.md) to identify what the operator can observe. Look for lost context, duplicate success counts and raw content in telemetry.
Explain which existing signal locates the problem. Recommend a new signal only if the existing ones cannot distinguish two situations that require different actions.

{{part:project-rules}}

Also check the baseline of each service the change touches: logs, traces and metrics with a configured exporter such as OpenTelemetry, and one place that handles unexpected errors, records them once and returns a safe response. Report each as present, missing or unverified with the file that shows it.

- A service this change creates, or a rule of the project this change breaks, needs a correction.
- A gap from before the change never sends the job back. List it under `## Missing baseline` with its consequence, and give the text of one separate job that would close the gaps.

{{part:review-report}} The baseline section is the one exception to reporting only on the change.
