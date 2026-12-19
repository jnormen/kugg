"""Black box tests for planned reviews of committed, disposable projects."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "src/Kugg.Core/Boards/Skills/review/repository-health/score.py"


class ReviewReuse(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        home = Path(temp.name)
        self.root = home / "repo"
        self.root.mkdir()
        self.cache = home / "runner"
        self.report = home / "report.md"
        self.outcome = home / "report.md.outcome"
        self.env = {k: v for k, v in os.environ.items() if not k.startswith("GIT_")}
        self.env["KUGG_REVIEW_CACHE"] = str(self.cache)
        self.scope = []
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        for i in range(1, 13):
            (self.root / f"part{i:02}.py").write_text(f"def unit{i}(): return {i}\n")
        self.data = dict(production="1-11", tests="12", other="", context="project rules v1")
        self.commit()

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, env=self.env).decode().strip()

    def commit(self, path=None):
        if path:
            (self.root / path).write_text("raise ValueError()\n")
        self.git("add", ".")
        self.git("-c", "commit.gpgSign=false", "commit", "-qm", "test")
        self.data["commit"] = self.git("rev-parse", "HEAD")

    def invoke(self, data, *args, fail=False):
        result = subprocess.run([sys.executable, "-I", "-B", SCRIPT, *args, *self.scope], cwd=self.root,
                                input=json.dumps(data).encode(), capture_output=True, env=self.env)
        if fail:
            self.assertNotEqual(result.returncode, 0)
            self.assertFalse(self.outcome.exists())
            return result.stderr.decode()
        self.assertEqual(result.returncode, 0, result.stderr)
        return result.stdout

    def plan(self):
        return json.loads(self.invoke(self.data, "--plan"))

    def finish(self, plan, fail=False, **changes):
        checks = [dict(file=i, line=1, anchor=(self.root / plan["details"][str(i)]["path"]).read_text().strip(),
                       challenge=f"Does unit{i} still return its unit number?", evidence=f"Checked boundary {i}", links=[])
                  for i in plan["read"]]
        data = dict(self.data, plan=plan["plan"], checks=checks, findings=[], summary="Complete",
                    evidence="Checked all cross-file contracts", complexity="Branches checked",
                    cohesion="Checked shared state")
        data.update(changes)
        return self.invoke(data, "--report", self.report, "--perfect", "OK", "--below", "FIX", fail=fail)

    def test_unchanged_files_need_new_checks_even_when_the_last_review_missed_a_caller(self):
        first = self.plan()
        self.finish(first)
        self.commit("part02.py")
        plan = self.plan()
        self.assertEqual(plan["read"], list(range(1, 13)))
        self.assertEqual(set(map(int, plan["details"])), set(plan["read"]))
        self.assertFalse(plan["reuse"])
        self.finish(plan, checks=[], fail=True)
        self.finish(plan)
        report = self.report.read_text(encoding="utf-8")
        self.assertEqual(report.count("Checked boundary"), 12)
        self.assertIn(first["commit"], report)
        state, = self.cache.glob("*.json")
        self.assertNotIn("Checked boundary", state.read_text())
        self.assertEqual(self.git("status", "--porcelain"), "")

    def test_stale_approval_does_not_cover_a_new_finding_on_unchanged_code(self):
        self.finish(self.plan())
        self.finish(self.plan(), findings=[self.risk(11)])
        self.assertEqual(self.outcome.read_text(), "FIX")

    def test_numbered_placeholders_cannot_score_a_perfect_review(self):
        plan = self.plan()
        rows = [dict(file=i, line=1, evidence=f"No review performed. File {i}.", links=[]) for i in plan["read"]]
        self.finish(plan, checks=rows, fail=True)

    def risk(self, number):
        return dict(file=number, line=1, kind="lost error", severity="minor", impact="Hidden failure",
                    fix="Propagate errors", verify="Reject a write")

    def test_exclusion_cannot_hide_a_prior_risk(self):
        self.finish(self.plan(), findings=[self.risk(4)])
        self.data.update(production="1-3,5-11", other="4")
        plan = self.plan()
        self.assertFalse(plan["reuse"])
        reason = dict(file=4, kind="generated", reason="Generated output")
        self.assertIn("prior", self.finish(plan, exclusions=[reason], fail=True))

    def test_debt_cannot_disappear(self):
        self.finish(self.plan(), findings=[self.risk(4)])
        self.assertEqual(self.outcome.read_text(), "FIX")
        self.commit("part01.py")
        plan = self.plan()
        self.assertIn(4, plan["read"])
        self.assertIn("prior", self.finish(plan, fail=True))
        self.finish(plan, findings=[self.risk(4)])
        self.assertEqual(self.outcome.read_text(), "FIX")
        self.commit("part04.py")
        plan = self.plan()
        self.finish(plan, resolutions={"1": "Rejected write now raises ValueError at part04.py:1."})
        self.assertEqual(self.outcome.read_text(), "OK")

    def test_context_classification_corruption_and_concurrent_replacement(self):
        old = self.plan()
        self.data["context"] = "policy v2"
        self.finish(old, fail=True)
        self.data.update(context="project rules v1", production="1-10", tests="11-12")
        self.finish(old, fail=True)
        self.data.update(production="1-11", tests="12")
        self.finish(old, findings=[self.risk(5)])
        self.finish(old, fail=True)
        state, = self.cache.glob("*.json")
        state.write_bytes(b"broken")
        self.assertEqual(len(self.plan()["read"]), 12)

    def test_worktrees_share_findings_but_other_clones_do_not(self):
        self.finish(self.plan(), findings=[self.risk(5)])
        original = self.root
        self.git("worktree", "add", "-q", "--detach", "../linked")
        self.root = original.parent / "linked"
        self.assertEqual(self.plan()["prior"]["1"]["file"], 5)
        self.assertEqual(len(self.plan()["read"]), 12)
        self.git("clone", "-q", str(original), "../other")
        self.root = original.parent / "other"
        self.assertFalse(self.plan()["prior"])

    def test_card_carries_open_findings_but_no_approvals_to_another_clone(self):
        card = self.root.parent / "card"
        card.mkdir()
        self.scope = ["--card-dir", card]
        self.finish(self.plan(), findings=[self.risk(4)])
        self.assertFalse(self.cache.exists())
        self.git("clone", "-q", ".", "../other")
        self.root = self.root.parent / "other"
        plan = self.plan()
        self.assertEqual(plan["prior"]["1"]["file"], 4)
        self.assertEqual(len(plan["read"]), 12)
        self.assertIn("prior", self.finish(plan, fail=True))
        (card / "review-history.json").write_bytes(b"broken")
        self.assertIn("history", self.invoke(self.data, "--plan", fail=True))
        self.scope = ["--card-dir", self.root]
        self.assertIn("outside", self.invoke(self.data, "--plan", fail=True))
        self.scope = []
        self.assertFalse(self.plan()["prior"])

    def test_cache_off_never_writes_or_reuses(self):
        self.env["KUGG_REVIEW_CACHE"] = "off"
        self.finish(self.plan())
        self.assertFalse(self.cache.exists())
        self.assertFalse(self.plan()["reuse"])

    def test_changed_rules_and_unknown_scope_fall_back_to_full(self):
        self.finish(self.plan())
        self.commit("project.toml")
        self.data.update(production="1-11,13")
        self.assertFalse(self.plan()["reuse"])
        self.finish(self.plan())
        (self.root / "project.toml").write_text("mode = 'other'\n")
        self.commit()
        self.assertFalse(self.plan()["reuse"])
        self.data.pop("context")
        self.assertFalse(self.plan()["reuse"])


if __name__ == "__main__":
    unittest.main()
