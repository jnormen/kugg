"""Scripted decisions for the dispatcher when checks fail or main moves after approval."""
from pathlib import Path
import subprocess
import time

from delivery_agent import deliver
from factory import clean_env, git, require, run_agent
from planned_agent import assignment, suite, tests


def preview_merge(tree, source, target):
    preview = subprocess.run(["git", "merge-tree", "--write-tree", source, target], cwd=tree,
                             capture_output=True, text=True, timeout=30, env=clean_env())
    require(preview.returncode == 0 or (preview.returncode == 1 and "service.py" in preview.stdout), preview)
    return preview


def integrate(tree, role, source, target):
    preview = preview_merge(tree, source, target)
    merge = subprocess.run(["git", "-c", "rerere.enabled=false", "merge", "--no-ff", "--no-commit", target],
                           cwd=tree, capture_output=True, timeout=30, env=clean_env())
    if role == "refresh":
        require(preview.returncode == merge.returncode == 0 and
                git(tree, "write-tree") == preview.stdout.strip(), "Changed clean merge")
        outcome = "RECHECK"
    else:
        require(preview.returncode == merge.returncode == 1 and
                git(tree, "diff", "--name-only", "--diff-filter=U") == "service.py", "Expected CLI conflict")
        # Retain the new output option and the target's stable ordering.
        ours = git(tree, "show", ":2:service.py")
        require("sort_keys=True" in git(tree, "show", ":3:service.py") and "json.dumps(result)" in ours, ours)
        (tree / "service.py").write_text(ours.replace("json.dumps(result)", "json.dumps(result, sort_keys=True)") + "\n")
        git(tree, "add", "service.py")
        tests(tree)
        outcome = "RESOLVED"
    require(git(tree, "rev-parse", "HEAD", "main").splitlines() == [source, target], "Moved input")
    git(tree, "diff", "--cached", "--check")
    git(tree, "commit", "-qm", "Integrate target on the card branch")
    return outcome, f"{source} + {target} -> " + git(tree, "rev-parse", "HEAD")


def dispatch(role, visit, root):
    tree = Path.cwd()
    if role == "checks":
        head = git(tree, "rev-parse", "HEAD")
        run = suite(tree)
        return ("PASS" if run.returncode == 0 else "FAIL"), f"Verified commit: {head}\n{run.stderr}"
    if role == "builder" and (tree / "test_pending.py").exists():
        path = tree / "service.py"
        if root.name != "conflict":
            failed, = [p for p in visit.parent.glob("visit-*/checks.md") if "TypeError: read-only snapshot" in p.read_text()]
            require(failed.read_text().splitlines()[0] == "Verified commit: " + git(tree, "rev-parse", "HEAD"),
                    "Stale failure")
            path.write_text(path.read_text().replace('result["pending"] =', 'result = dict(result)\n            result["pending"] ='))
            git(tree, "commit", "-qm", "Extend a copy of the snapshot", "--", path.name)
        return None, "Verified commit: " + git(tree, "rev-parse", "HEAD") + "\n" + tests(tree)

    first = root / "repair.review"
    if not first.exists() or root.name == "red" or role not in ("merge", "approver", "refresh", "resolver", "pr-create"):
        return assignment(role, visit, root, verify_build=root.name != "red")

    head = git(tree, "rev-parse", "HEAD")
    original, base = first.read_text().split()
    if role == "merge" and head == original:
        # The driver advances main only once the first approval is on record.
        (root / "waiting").touch()
        deadline = time.monotonic() + 30
        while not (root / "advanced").exists():
            require(time.monotonic() < deadline, "Missing external writer")
            time.sleep(.1)
        target = git(tree, "rev-parse", "main")
        require(target != base, "Expected main to advance")
        preview = preview_merge(tree, head, target)
        return ("CONFLICT" if preview.returncode else "REVIEW_REQUIRED"), f"{head} vs {target}\n{preview.stdout}"
    if role == "approver" and head == original:
        return "UPDATE_REQUIRED", f"Combined revision needs testing. {head} vs " + git(tree, "rev-parse", "main")
    if role in ("refresh", "resolver"):
        require(head == original, "Unexpected source before integration")
        return integrate(tree, role, head, git(tree, "rev-parse", "main"))
    outcome, report = deliver(role, "revised")
    with (root / "repair.pr").open("a") as log:
        if role == "pr-create":
            log.write(f"update {head} main\n")
        elif role == "approver":
            log.write("comment " + (root / "revised.review").read_text() + "\n")
        else:
            merged = git(tree, "rev-parse", "main")
            report += " " + merged
            log.write(f"merge\nmerged {merged}\n")
    return outcome, report


if __name__ == "__main__":
    run_agent(dispatch)
