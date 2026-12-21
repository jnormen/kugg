# ADR 0001 · Run eligible work without a default concurrency limit

Accepted on 21 December 2026.

## Context

The built-in and automatic personal runners previously took up to eight steps at once.
Manual and standalone runners defaulted to one. A step can run several agents in
parallel, so those defaults gave little indication of actual resource use. A single
step with five reviewers can start five agents.

## Decision

All Kugg runners default to unlimited concurrency. Each runner can apply two
independent positive limits in code. Leaving either limit unset removes that
constraint.

- `MaxConcurrentSteps` limits the steps a runner takes at once. The runner waits
  for room before requesting another assignment and holds the place through reporting.
  The existing `kugg runner --concurrency N` option still sets this limit.
- `MaxConcurrentAgents` limits agent members across the runner's cards and
  harnesses. Each agent waits for its own place. With five parallel reviewers and
  three free places, three start immediately. Each completion lets another start.
  The step waits for all five. Built-in actions and reused results need no agent place.

The limits can be combined. No new settings or command-line options are needed.
The board still determines which members can run in parallel. Runner eligibility,
leases, authorization, checkout locks and exclusive targets still apply.

## Alternatives and consequences

A fixed step limit can leave a capable machine idle while allowing many agent
processes on another. Reserving all agent places for a parallel step together
would block a group larger than the runner's limit indefinitely.

With no default limit, a burst of eligible work can exhaust memory, CPU or provider
quotas. A runner with only an agent limit can still hold leases while its members
wait. Revisit user-facing controls if measurements show resource pressure, throttling
or work waiting on one machine while another eligible machine is idle.

The recovery cache stays bounded independently of unlimited execution. A runner
may have to repeat work if a complete unacknowledged result has been evicted.
Existing checks for a fresh lease and identical inputs still apply.

## Evidence

- [Runner acquisition and reporting](../../src/Kugg.Core/Features/Runners/RemoteRunner.cs)
- [Agent execution](../../src/Kugg.Core/Features/CardExecution/StepRunner.cs)
- [Recovery checks](../../src/Kugg.Core/Features/Runners/RemoteRunner.Recovery.cs)
- [Parallel steps and shared agent limits](../../tests/Kugg.Tests/Features/CardExecution/RepolessBoardTests.cs)
