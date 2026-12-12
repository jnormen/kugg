---
name: C# project conventions
description: "Use the SDK, language features and diagnostics selected by the target project."
access: read-only
tools: Read, Grep, Glob
---

# C# project conventions

Apply only to C# projects. Check the target framework, language version, nullable context, analyzers and shared build settings first. Use C# 15 features only where supported and consistent with nearby code.
Keep cancellation and nullability contracts explicit, dispose owned resources and avoid synchronous waits on asynchronous work. Build each affected target with the repository’s SDK and test consumers of changed public APIs.
