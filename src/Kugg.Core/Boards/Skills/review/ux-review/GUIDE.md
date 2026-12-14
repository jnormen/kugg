# Can someone finish the whole task?

Experience review follows a person from their starting point to the result, including what happens if an action fails.

## What it uses

The user’s goal, normal entry point, changed interactions and relevant failure or empty states.

## How it works

```text
Start as the user → follow the shortest route
             ↓
Try back, reload, keyboard and failed save
             ↓
Identify where progress, context or work is lost
```

## Example

A settings form may look correct but erase a person’s input after a rejected save. The review records the exact steps and what the person has to re-enter.

## Technical detail

Checks selection, focus, screen-reader cues and direct links. Each finding cites an interaction and an observable way to verify a correction.
