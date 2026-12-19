# Which conventions apply?

Use the card's checkout, requested paths and change set. The optional [detector](detect.py) reads committed Git objects, including selected package script names. It executes no project files. Use Git and Python 3.9+ on the runner. No package installation is necessary.

## Decision

1. Match the affected paths to manifests, parent workspaces and consumers. Without a usable detector inspect them directly.
2. Open the relevant language guides in the same version of the skills. For an unfamiliar stack follow its local configuration and CI.
3. Identify the configured tools and gaps. Actual checks supply the evidence.

For a Go service with a TypeScript client, check both sides of a changed contract. A README generator written in Python does not by itself require running Python tests on every client change.

## Limits

Local Git checks in the Python helper inherit only system and user directory settings. They disable terminal prompts and lazy fetching. If required objects are missing, obtain a complete checkout before retrying.

HEAD excludes uncommitted changes. Each stack shows up to eight manifests and the profile shows twelve lock files, with overflow counts. Use repeated `--path` to prioritize nearer roots. The detector skips symlinks, submodules and common dependency and output directories. It can miss relevant paths or list examples. Confirm coverage separately, including generated files, deleted projects and untracked changes. Conflicting package managers require inspection of the workspace and CI.
