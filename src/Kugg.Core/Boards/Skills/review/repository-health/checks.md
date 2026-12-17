# Maintenance risks across languages

Review production and tests independently, then follow their shared contracts. Use native analyzers where available. Record the commands, scope and any manual substitutes. Treat these signals as leads requiring evidence.

1. **Control flow.** Look for long methods, deep nesting, branches scattered through the same operation, complex conditions and nested ternaries. Check cognitive and cyclomatic complexity. Investigate around 31 lines, nesting depth 3 or cognitive complexity 15. Use the declaration line and one of `long method`, `deep nesting`, `complex method`, `bumpy road`, `brain method` for overlapping method metrics.
2. **Cohesion.** Check unrelated responsibilities, files with many types, large classes, excess dependencies and logic hidden in setup. Size alone proves nothing.
3. **Naming.** Identify names that hide intent, vocabulary drift, unexplained limits and repeated internal keys. Preserve independent wire expectations.
4. **Duplication.** Look for copies of an existing decision, even under renamed variables. Confirm that the copies must evolve together. Independent test setup and similar examples can be useful.
5. **Contracts.** Trace parameter groups, flags, primitive IDs and string states to callers that could misuse them.
6. **Dead code.** Check unreachable paths, misleading comments, abandoned branches and unused dependencies. Verify suspected invented APIs against the pinned version and actual callers.
7. **Errors.** Look for swallowed errors, lost stack traces, broad catches, resource leaks, exceptions used for normal flow and opaque tool failures.
8. **Abstractions.** Look for speculative layers, pass-through wrappers, misplaced responsibilities, hidden dependencies and shared mutable state. Try removing a layer, flag or dependency. What required behaviour, boundary or independently used variation would disappear? Prefer existing capabilities when they cover the requirement.
9. **Concurrency and nulls.** Check blocking, unobserved work, cancellation, races, retry safety and missing null proofs. A proven non-null path needs no new guard.
10. **Build and conventions.** Check warnings, suppressions, repository rules, logging, clocks and testability. Trace disabled checks and test skips to their rationale. Would a wrong result still pass through weakened assertions, excessive mocking, updated snapshots or test-specific production branches? Check surviving mutants when available. Language modernization and style are advisory.
11. **Architecture.** Inspect dependency direction, cycles, fan-in/out, coupling, module boundaries and discoverability across the entire repository.

Use minor for concrete local maintenance costs, severe for significant failure or change risk, critical for confirmed centralised logic combining extreme complexity and size or unrelated responsibilities. Use one finding per risk and declaration. Include every affected file of a shared rule. Distinct risks need distinct evidence. Preserve readability and test independence.
