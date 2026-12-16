# Start or follow a card

Choose a workspace, then an eligible board. A card already created in Jobs keeps its ID. Use takeover for that card. For a new request, use creation.

| Starting point | What to send |
| --- | --- |
| The card already has a repository | Keep it. Omit repository and branch on takeover. |
| A matching checkout | Send the credential-free remote, Git user and current branch, even for an initial step without Git. |
| A specific repository chosen on another machine | Send its registered identity. Let the worker find its branch. |
| Outside Git with no repository selected | Start without repository or branch. |

For example, a research step can finish without Git. If the card later asks which repository to use, relay the question, wait for the owner and send the answer on that same card and visit. Follow the returned board and card IDs after any handoff. A workspace’s repository list is never a reason to guess the first checkout.

For interrupted personal runs, follow the dedicated recovery procedure in [the launcher](SKILL.md). A takeover can change the owner and must never substitute for recovery.
