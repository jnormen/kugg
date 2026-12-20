"""Scripted Enterprise assignments for the isolated restart probe."""
import json
from pathlib import Path
import subprocess
import sys
import time

from delivery_agent import deliver
from factory import clean_env, git, require, run_agent

REQUEST = "Restore all expired items at second 60 inclusive after restart, except while paused."
RULE = 'not paused and item["expires"] <= now'


def regression(repo, broken=False, *, expired=False):
    run = subprocess.run([sys.executable, "-B", "test_service.py"], cwd=repo, env=clean_env(),
                         capture_output=True, text=True, timeout=15)
    if expired:
        require(run.returncode == 1 and "FAIL: test_batch_at_expiry" in run.stderr and
                "AssertionError: 4 != 0" in run.stderr, run.stderr)
    elif broken:
        require(run.returncode == 1 and "AssertionError: 1 != 0" in run.stderr, run.stderr)
    else:
        require(run.returncode == 0 and "test_single_expired_item) ... ok" in run.stderr, run.stderr)
    return run.stderr


def batch_results(repo):
    def run(second, *flags):
        raw = subprocess.check_output([sys.executable, "-B", "service.py", "probe", "batch", "4",
                                       str(second), *flags], cwd=repo, env=clean_env(), timeout=15)
        result = json.loads(raw)
        require(result["health"] == "ready" and result["count"] == 4, result)
        return result
    return [run(59), run(60), run(60, "--pause")]


def probe(repo):
    return [row["done"] for row in batch_results(repo)]


def repair_delivery(role, root):
    """Keep the simulated PR outside both the checkout and the runner's receipts."""
    history = root / "repair.pr"
    source = git(Path.cwd(), "rev-parse", "HEAD")
    if role == "pr-create":
        with history.open("x") as log:
            log.write(f"open {source} main\n")
        return deliver(role, "repair")
    if role == "approver":
        decision = deliver(role, "repair")
        with history.open("a") as log:
            log.write(f"comment {(root / 'repair.review').read_text()}\n")
        return decision

    approved, target = (root / "repair.review").read_text().split()
    require(source == approved, "Source changed after approval")
    events = history.read_text().splitlines()
    expected = [f"open {source} main", f"comment {source} {target}"]
    repo = root / "repo"
    if events != expected:
        head = git(repo, "rev-parse", "main")
        require(events == expected + ["merge", f"merged {head}"], "Unconfirmed delivery")
        require(git(repo, "show", "-s", "--format=%P", head).split() == [target, source], "Wrong parents")
        return "MERGED", f"Verified existing local merge {head}."
    with history.open("a") as log:
        log.write("merge\n")
    outcome, report = deliver(role, "repair")
    head = git(repo, "rev-parse", "main")
    with history.open("a") as log:
        log.write(f"merged {head}\n")
    return outcome, f"{report} {head}."


def assignment(role, visit, root):
    tree = Path.cwd()
    if role == "intake":
        (visit / "intake.md.type").write_text("bug")
        return "ACCEPT", "## Title\n" + REQUEST
    if role == "dispatcher":
        return "BUG", "## Classification\nRestart regression."
    if role == "investigator":
        failure = regression(tree, broken=True)
        report = ("## Reproduction and expected behaviour\nExpired item stays active. " + REQUEST +
                  "\n\n## Acceptance criteria\n- AC-1 **Given** a batch expiring at second 60\n"
                  "  **When** the dispatcher restarts\n  **Then** " + REQUEST +
                  "\n  Verify: test — python3 -B test_service.py and service.py probe\n")
        (visit.parent / "spec.md").write_text(report)
        baseline = "## Baseline on " + git(tree, "rev-parse", "HEAD") + "\n" + failure
        return "CONFIRMED", baseline + "\n" + report
    if role == "fixer":
        prior = list(visit.parent.glob("visit-*/verifier.receipt.json"))
        if prior:
            require(len(prior) == 1 and json.loads(prior[0].read_text())["Outcome"] == "CHANGES", prior)
            tests = tree / "test_service.py"
            boundary = ('    def test_batch_at_expiry(self):\n'
                        '        self.assertEqual(4, probe("batch", 4, 60, False)["done"])\n\n')
            marker = "class Recovery(unittest.TestCase):\n"
            tests.write_text(tests.read_text().replace(marker, marker + boundary))
            regression(tree, expired=True)
        candidate = RULE.replace("<=", "<") if root.name == "expiry" and not prior else RULE
        path = tree / "service.py"
        old = RULE.replace("<=", "<") if prior else "False"
        draft = root / "draft.py"
        if draft.exists():
            require(path.read_bytes() == draft.read_bytes(), "Lost unfinished repair")
        else:
            path.write_text(path.read_text().replace(f"if {old}:", f"if {candidate}:"))
            if root.name == "interrupted":
                draft.write_bytes(path.read_bytes())
                print(json.dumps({"type": "item.completed", "item": {"type": "file_change",
                                  "changes": [{"path": "service.py"}]}}), flush=True)
                sys.exit(17)  # Lose the agent before it can commit or report.
        regression(tree)
        git(tree, "commit", "-qm", "Restore expired work", "--", "service.py", "test_service.py")
        if prior:
            return None, f"{prior[0].parent.name}/verifier: test_batch_at_expiry failed (4 != 0), then passed."
        return None, "Original regression passed."
    if role == "checks":
        regression(tree)
        return "PASS", "Regression passed on " + git(tree, "rev-parse", "HEAD")
    if role == "verifier":
        review = root / "review"
        if review.is_dir() and not list(visit.parent.glob("visit-*/verifier.receipt.json")):
            (review / "ready").touch()
            deadline = time.monotonic() + 180
            while not (review / "answer.json").exists():
                require(time.monotonic() < deadline, "Missing verification")
                time.sleep(.1)
            answer = json.loads((review / "answer.json").read_text())
            return answer["outcome"], answer["report"]
        counts = probe(tree)
        head = git(tree, "rev-parse", "HEAD")
        report = f"Verified commit: {head}\nbefore, at expiry, paused = {counts}"
        return ("PASS" if counts == [0, 4, 0] else "CHANGES"), report
    if role in ("code", "test", "observability", "security", "health", "design", "testing", "general"):
        return "PASS", "Scripted review."
    if role == "docs":
        return "UNCHANGED", "No documentation change."
    require(role in ("pr-create", "approver", "merge"), role)
    outcome, report = repair_delivery(role, root)
    if role == "merge" and root.name == "restart" and not (root / "delivered").exists():
        # Git has advanced. Hold back the report until the test kills the server.
        (root / "delivered").touch()
        deadline = time.monotonic() + 30
        while not (root / "server-down").exists():
            require(time.monotonic() < deadline, "Server not stopped")
            time.sleep(.05)
        (root / "abandoned").touch()
        sys.exit(18)
    return outcome, report


if __name__ == "__main__":
    run_agent(assignment)
