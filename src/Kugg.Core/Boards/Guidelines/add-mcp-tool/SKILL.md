---
name: MCP tool conventions
description: "Add a discoverable tool with a predictable contract."
access: read-only
tools: Read, Grep, Glob
---

# MCP tool conventions

Follow an existing registration in the target server. Give the tool a stable name, concise description and explicit parameter descriptions. Declare side effects accurately. Reuse the service’s authorization and domain logic.
Verify discovery, argument validation, cancellation and the returned structured content through an MCP client. For a state change document what a caller should do if the response is lost. Keep protocol output separate from diagnostics.
