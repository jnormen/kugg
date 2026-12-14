# Would the tests notice a new fault?

Mutation testing makes small temporary changes that should break behaviour. A test that catches the change demonstrates what it protects.

## What it uses

The code changed by the card, its tests and the project’s mutation tool when one is available.

## How it works

```text
Any changed code to exercise?
├─ No → PASS, explain there was nothing to mutate
└─ Yes → try small faults and run the tests
         ├─ Run could not finish → UNMEASURED with command and error
         ├─ A test missed an observable fault, or none covered it
         │  └─ FAIL with the line and what a test needs to check
         └─ All faults caught or equivalent → PASS with reasons for equivalents
```

## Example

Suppose an age check should accept someone who is exactly 18. Changing “at least 18” to “over 18” should turn a test red. If it stays green, the boundary may lack coverage.

## Technical detail

Measures changed lines. Equivalent changes have no observable effect and need a reason. Records tool, commit, measured files and missed faults. A manual sample of up to three faults is identified as a sample.
