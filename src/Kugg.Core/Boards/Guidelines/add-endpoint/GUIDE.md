# Extend a service with a new operation

This guideline helps a service expose an operation consistently and identify who may use it on which records.

## What it uses

A neighbouring endpoint, the service’s contracts, caller permissions and expected request and response.

## How it works

```text
Find the neighbouring route → match its conventions
             ↓
Identify access and validation rules
             ↓
Check valid, malformed and unauthorized requests
```

## Example

A new invoice download must return the correct invoice to its owner and reject a request for someone else’s invoice. Existing clients should still recognize the error format.

## Technical detail

Guides the implementer on HTTP method, request types, cancellation, bounded collections, routing-layer tests and updating an existing API description.
