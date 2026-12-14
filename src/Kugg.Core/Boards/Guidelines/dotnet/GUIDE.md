# Verify .NET changes

Use this guidance for affected .NET roots or consumers. Inspect the nearest project and solution, global.json, imported build settings and target frameworks. For C# read the sibling `../csharp-15/SKILL.md`.

## Decision

Match CI, SDK, analyzers and test host (VSTest or Microsoft.Testing.Platform). Build every affected target and confirm which projects and categories ran. Check project references and public consumers. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

A passing default target can miss a failed second framework or tests filtered out by the runner.
