# Match the C# conventions of this service

This guideline helps a C# change build in the project people already use. The project’s own settings determine which language features are available.

## What it uses

The target frameworks, SDK and language versions, analyzers and shared build settings.

## How it works

```text
Is this a C# project?
├─ No → this guidance does not apply
└─ Yes → inspect supported versions and nearby code
         ↓
         build affected targets and test changed contracts
```

## Example

A service using an older language version should keep compiling after a small fix. The presence of a guideline named C# 15 does not require the service to upgrade.

## Technical detail

Guidance covers nullable values, disposal of owned resources, cancellation and asynchronous operations. Public API changes should be checked against consumers.
