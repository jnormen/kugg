"""Scripted PR adapter for temporary, local-only Git targets."""
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from factory import git, require


def deliver(role, scenario):
    tree = Path.cwd()
    main = (tree / git(tree, "rev-parse", "--git-common-dir")).resolve().parent
    require(main != tree and main.parent == Path(__file__).resolve().parent.parent,
            ("not a fixture worktree", tree, main))
    source = git(tree, "rev-parse", "HEAD")
    receipt = main.parent / (scenario + ".review")
    if role == "pr-create":
        if scenario.startswith("pair"):
            # Neither card can approve until both branches exist on the original base.
            (main.parent / (scenario + ".ready")).touch()
            deadline = time.monotonic() + 40
            while len(list(main.parent.glob("pair*.ready"))) != 2:
                require(time.monotonic() < deadline, "Missing sibling branch")
                time.sleep(.1)
        return None, "Local review ready."
    if role == "approver":
        target = git(main, "rev-parse", "main")
        with receipt.open("x") as handle:
            handle.write(source + " " + target)
        check = subprocess.run(["git", "merge-tree", "--write-tree", target, source],
                               capture_output=True, text=True, timeout=30)
        if check.returncode == 1 and "greeting.txt" in check.stdout:
            return "CONFLICT", "The approved sibling already changed greeting.txt."
        require(check.returncode == 0, "Cannot verify mergeability")
        return "APPROVED", "Approved.\n\n## Approval summary\nReady to merge."
    if role == "merge":
        require(receipt.read_text().split() == [source, git(main, "rev-parse", "main")], "Stale approval")
        if scenario == "blocked":
            return "BLOCKED", "Required check unavailable. Who can restore the check?"
        if scenario == "conflict":
            # A different writer changes the target between approval and delivery.
            (main / "greeting.txt").write_text("Goodbye\n")
            git(main, "add", "greeting.txt")
            git(main, "commit", "-qm", "external policy")
            result = subprocess.run(["git", "merge-tree", "--write-tree", "main", source],
                                    capture_output=True, text=True, timeout=30)
            require(result.returncode == 1 and "greeting.txt" in result.stdout, "Expected Git conflict")
            return "CONFLICT", "The target and the card both define greeting.txt."
        git(main, "merge", "--no-ff", source, "-m", "verified delivery")
        return "MERGED", "Merged locally."
    require(scenario != "blocked", "Unexpected resolver invocation")
    target = git(tree, "rev-parse", "main")
    result = subprocess.run(["git", "-c", "rerere.enabled=false", "merge", "--no-ff", "--no-commit", target],
                            capture_output=True, timeout=30)
    require(result.returncode == 1, "Expected a conflict in the card branch")
    require(git(tree, "diff", "--name-only", "--diff-filter=U") == "greeting.txt", "Wrong conflict")
    git(tree, "merge", "--abort")
    require(git(tree, "rev-parse", "HEAD") == source and not git(tree, "status", "--porcelain"), "Partial resolution")
    return "ASK", "Which greeting.txt version should be retained? The merge was aborted."


def main():
    prompt = Path(re.search(r"Read the file '(.+?)' and follow", " ".join(sys.argv)).group(1))
    role = prompt.name.removesuffix(".prompt.txt")
    tools = Path(__file__).resolve().parent
    if role == "dispatcher" and (tools / "hold").exists():
        (tools / "working").touch()
        time.sleep(60)
        raise TimeoutError("Stop request did not interrupt the dispatcher")
    if role not in ("pr-create", "approver", "merge", "resolver"):
        os.execvp("dotnet", ["dotnet", os.environ["KUGG_TEST_AGENT_DLL"], "codex", *sys.argv[1:]])
    title = (prompt.parent.parent / "feature.md").read_text()
    scenario = title.split()[-1]
    require(scenario in ("pairA", "pairB", "blocked", "conflict"), title)
    outcome, message = deliver(role, scenario)
    (prompt.parent / (role + ".md")).write_text(message)
    if outcome:
        (prompt.parent / (role + ".md.outcome")).write_text(outcome)


if __name__ == "__main__":
    main()
