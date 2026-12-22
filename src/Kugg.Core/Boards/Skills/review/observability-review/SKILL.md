---
name: Observability review
description: "Trace a failed operation from an operator’s first symptom to the responsible step."
access: read-only
tools: Read, Grep, Glob
---

# Observability review

Follow a request through handoffs, retries and completion. Choose one plausible failure and use the [signal checklist](signal-bars.md) to identify what the operator can observe. Look for lost context, duplicate success counts and raw content in telemetry.
Explain which existing signal locates the problem. Recommend a new signal only if the existing ones cannot distinguish two situations that require different actions.

{{part:review-report}}
