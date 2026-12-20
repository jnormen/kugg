"""Scripted wording edit and non-visual feature for the local dispatcher fixture."""
import json
from pathlib import Path
import subprocess
import sys

from bug_agent import repair_delivery
from factory import clean_env, git, require, run_agent

TEST = '''import json
import subprocess
import sys
import unittest


class Pending(unittest.TestCase):
    def test_pending_before_expiry(self):
        raw = subprocess.check_output([sys.executable, "-B", "service.py", "probe", "demo", "2", "59", "--pending"])
        self.assertEqual(2, json.loads(raw)["pending"])
'''


def suite(tree):
    run = subprocess.run([sys.executable, "-B", "-m", "unittest", "-v"], cwd=tree, env=clean_env(),
                         capture_output=True, text=True, timeout=15)
    require("Ran 2 tests" in run.stderr and "test_pending_before_expiry" in run.stderr, run.stderr)
    return run


def tests(tree, missing=False):
    run = suite(tree)
    if missing:
        require(run.returncode == 1 and "KeyError: 'pending'" in run.stderr, run.stderr)
    else:
        require(run.returncode == 0 and run.stderr.strip().endswith("OK"), run.stderr)
    return run.stderr


def feedback(visit, role):
    prompt = (visit / (role + ".prompt.txt")).read_text()
    return [p.read_text() for p in visit.parent.glob("response-*.md") if p.name in prompt]


def assignment(role, visit, root, *, verify_build=True):
    tree = Path.cwd()
    text = root.name == "text"
    risk = root.name == "risk"
    request = (visit.parent / "feature.md").read_text()
    if role == "intake":
        (visit / "intake.md.type").write_text("task" if text else "story")
        return "ACCEPT", "## Title\n" + ("Clarify batch wording" if text else "Count pending items on request")
    if role == "dispatcher":
        if root.name == "unclear":
            answers = feedback(visit, role)
            if not answers:
                return "ASK", "Where should the pending count appear, and under what conditions?"
            request, = answers
        return ("TEXT_EDIT" if text else "STORY"), "## Classification\n" + request
    if role == "editor":
        require(text and not (visit.parent / "spec.md").exists(), "Unexpected specification")
        path = tree / "README.md"
        path.write_bytes(path.read_bytes().replace(b"View the batch.", b"Inspect the batch."))
        git(tree, "commit", "-qm", "Clarify the probe description", "--", path.name)
        return "DONE", "Verified commit: " + git(tree, "rev-parse", "HEAD")
    if role == "spec-writer":
        if root.name == "unclear":
            report, = [p for p in visit.parent.glob("visit-*/dispatcher.md") if "--pending" in p.read_text()]
            require(report.parent.name in (visit / "spec-writer.prompt.txt").read_text(), "Missing handoff")
            request = report.read_text().removeprefix("## Classification\n")
        if risk:
            request = "\n".join([request, *feedback(visit, role)])
        spec = ("## Intent\n" + request + "\n\n## Acceptance criteria\n"
                "- AC-1 **Given** a batch of items\n  **When** I run probe with --pending\n"
                "  **Then** pending counts items still active, including while paused.\n"
                "  Verify: test — run the CLI before and at expiry, paused and without the flag.\n")
        (visit.parent / "spec.md").write_text(spec)
        return ("OWNER_APPROVAL_REQUIRED" if risk else "READY_TO_BUILD"), spec
    if role == "critic":
        if risk:
            decision, = feedback(visit, role)
            require(decision.startswith("Yes, implement"), "No approval for the revised specification")
        require("--pending" in (visit.parent / "spec.md").read_text(), "Missing requirement")
        return "PASS", "AC-1 covers the flag and compatibility."
    if role == "builder":
        require(not text, "Wording edit sent back for rework")
        (tree / "test_pending.py").write_text(TEST)
        red = tests(tree, missing=True)
        path = tree / "service.py"
        path.write_text(path.read_text().replace('        print(json.dumps(probe(label, int(count), int(now), "--pause" in sys.argv[5:])))',
            '        result = probe(label, int(count), int(now), "--pause" in sys.argv[5:])\n'
            '        if "--pending" in sys.argv[5:]:\n'
            '            result["pending"] = result["count"] - result["done"]\n'
            '        print(json.dumps(result))'))
        green = tests(tree) if verify_build else "Candidate submitted for checks."
        git(tree, "add", "service.py", "test_pending.py")
        git(tree, "commit", "-qm", "Report pending items on request")
        return None, "Verified commit: " + git(tree, "rev-parse", "HEAD") + "\n" + red + green
    if role == "approver" and text:
        original = (root / "repo" / "README.md").read_bytes()
        expected = original.replace(b"View the batch.", b"Inspect the batch.")
        if git(tree, "diff", "--name-only", "main", "HEAD") != "README.md" or (tree / "README.md").read_bytes() != expected:
            return "CHANGES", "## Approval summary\nThe diff exceeds the agreed wording."
    if role in ("pr-create", "approver", "merge"):
        return repair_delivery(role, root)
    head = git(tree, "rev-parse", "HEAD")
    proof = "Verified commit: " + head
    if role == "checks":
        return "PASS", proof + "\n" + tests(tree)
    if role == "acceptance":
        command = [sys.executable, "-B", "service.py", "probe", "audit", "3", "60"]
        for flags, pending in [([], None), (["--pending"], 0), (["--pending", "--pause"], 3)]:
            result = json.loads(subprocess.check_output(command + flags, cwd=tree, env=clean_env(), timeout=15))
            proof += f"\nAC-1 {flags} {result}"
            if result["done"] != (0 if "--pause" in flags else 3):
                return "CHANGES", proof
            if ("pending" in result) != (pending is not None) or result.get("pending") != pending:
                return "CHANGES", proof
        return ("PASS" if risk else "ROUTINE"), proof
    if role == "docs":
        return "UNCHANGED", "The internal probe has no published flag reference."
    require(role in ("general", "health", "security", "code", "test", "observability"), role)
    return "PASS", proof + "\nScripted review."


if __name__ == "__main__":
    run_agent(assignment)
