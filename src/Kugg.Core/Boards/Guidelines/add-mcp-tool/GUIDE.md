# Expose an operation an agent can discover and use

An MCP tool is a named operation a client can discover and call. This guideline helps make its inputs, permissions and effects predictable.

## What it uses

An existing tool registration, the service’s authorization rules and the operation’s intended effect.

## How it works

```text
Describe the tool and its inputs
             ↓
Use the existing permission and domain checks
             ↓
Verify discovery, invalid input and a successful call
```

## Example

A “create reminder” tool should say it saves a new reminder. If the reply is lost, the caller needs to know how to check whether the save already happened.

## Technical detail

Covers stable names, parameter descriptions, structured results, cancellation and keeping diagnostic output out of the protocol response.
