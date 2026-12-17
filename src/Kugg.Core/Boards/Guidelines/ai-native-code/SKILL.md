---
name: AI-native code
description: "Keep a behaviour easy to discover, change and verify within repository boundaries."
access: read-only
tools: Read, Grep, Glob
---

# AI-native code

Use the requested behaviour, a nearby example, its consumers and the repository's rules. Consider the next change to the same behaviour. Preserve correctness, security, compatibility and required verification. Apply only relevant principles.

1. **Context locality.** Keep rules that change together near their owner. Make their tests discoverable from that starting point.
2. **Minimal indirection.** Prefer a direct path to the decision. Retain layers that protect a contract or isolate variation.
3. **Semantic naming.** Use searchable terms shared by the request, domain and tests.
4. **Explicit dependencies.** Expose required inputs, side effects, ownership and failure modes at boundaries.
5. **Predictable structure.** Follow a comparable feature's layout and conventions.
6. **Machine-readable architecture.** Reuse authoritative schemas, manifests and dependency declarations. Update affected sources and generated views together.
7. **Executable intent.** Express the rule in a type, check or focused test that distinguishes a plausible mistake.
8. **Context isolation.** Keep unrelated features independent. Avoid duplicating shared decisions or expanding scope to reorganize existing code.

When specifying, name the entry point, affected contracts and observable check where known. When implementing, use these principles in the diff and verify affected consumers. When reviewing, report only a concrete regression with evidence, impact and a focused fix. A file count or token count alone cannot justify a finding. Include relevant evidence in the requested result without a separate checklist.
