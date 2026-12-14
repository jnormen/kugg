---
name: .NET conventions
description: "Check affected .NET projects with their own tools."
access: read-only
tools: Read, Grep, Glob
skills: [guidelines/csharp-15]
---

# .NET

Inspect the nearest project and solution, global.json, imported build settings and target frameworks. For C# read the sibling `../csharp-15/SKILL.md`. Match CI, SDK, analyzers and test host (VSTest or Microsoft.Testing.Platform). Build every affected target and confirm which projects and categories ran. Check project references and public consumers. Report the selected scope and any gaps. A passing default target can miss a failed second framework or tests filtered out by the runner.
