# Verify Java and Kotlin changes

Use this guidance for affected Java and Kotlin roots or consumers. Check Maven parents and modules or Gradle settings, wrapper version, JDK toolchain, profiles and source sets.

## Decision

Follow the configured lifecycle. Verify unit and integration phases, tags and excluded modules. Check downstream compilation, API consumers and configured package dependency rules. When a required tool or target is unavailable, state what could not be verified and why. Report the selected scope and observed results.

## Example

A unit test task may omit the separate integration suite that exercises persistence.
