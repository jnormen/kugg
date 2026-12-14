# Can the right person access only the right data?

This review checks the access and data boundaries affected by the proposed change.

## What it uses

The changed entry point, identity of its caller, ownership rules and the data or operation being accessed.

## How it works

```text
Trace request → identify caller and resource owner
              ↓
Locate the check that connects them
              ↓
Report any evidence-backed exposure and a verification case
```

## Example

A customer can view their own invoice. The review also checks how the service rejects a request for an invoice owned by a different customer.

## Technical detail

Includes reads, background tasks and cached results, error disclosure and path boundaries. Findings cite the affected code or interaction and redact sensitive values.
