---
name: Endpoint conventions
description: "Extend an HTTP API using the host service’s contracts."
access: read-only
tools: Read, Grep, Glob
---

# Endpoint conventions

Match the neighbouring route group, method conventions, request types and error format. Decide which caller may access the specific resource before reading or writing it. Bound collection sizes and propagate cancellation to dependencies.
Test a valid request, a malformed one and an inaccessible resource through the actual routing layer. Check compatibility of existing clients and update the service’s API description when present.
