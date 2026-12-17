"""Black-box controls for the repository reviewer using a disposable committed tree."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCRIPT = Path(__file__).resolve().parents[1] / "src/Kugg.Core/Boards/Skills/review/repository-health/score.py"


class RepositoryHealth(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.report = self.root / "job.md"
        self.outcome = self.root / "job.md.outcome"
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        (self.root / "old.py").write_text("run()\n")
        self.commit()
        (self.root / "test.flow").write_text("verify()\n")
        self.commit()
        self.command = [sys.executable, "-I", "-B", SCRIPT]
        inventory = json.loads(subprocess.check_output(self.command, cwd=self.root))
        ids = {name: int(i) for i, name in inventory["files"].items()}
        self.source = ids["old.py"]
        self.review = dict(commit=inventory["commit"], production=str(self.source), tests=str(ids["test.flow"]),
                           other="", summary="Reviewed the entire tree.", evidence="Read both files.", findings=[])

    def git(self, *args):
        subprocess.check_call(["git", *args], cwd=self.root)

    def commit(self):
        self.git("add", ".")
        self.git("-c", "commit.gpgSign=false", "commit", "-qm", "Fixture")

    def score(self, valid=True):
        result = subprocess.run(self.command + ["--report", self.report, "--perfect", "OK", "--below", "REPAIR"],
                                cwd=self.root, input=json.dumps(self.review).encode(), capture_output=True)
        if not valid:
            self.assertNotEqual(result.returncode, 0)
            self.assertFalse(self.outcome.exists())
            return
        self.assertEqual(result.returncode, 0, result.stderr)
        return self.report.read_text(encoding="utf-8"), self.outcome.read_text()

    def risk(self, kind, severity):
        return dict(file=self.source, line=1, kind=kind, severity=severity, impact="Failure is hidden.",
                    fix="Propagate errors.", verify="Simulate failure.")

    def scan(self, *flags):
        command = [sys.executable, "-I", "-B", *flags, SCRIPT, "--scan"]
        return subprocess.check_output(command, cwd=self.root, input=json.dumps(self.review).encode()).decode()

    def test_local_scan_finds_committed_repetition_and_markers_without_deducting(self):
        block = "".join(f"verify(value_{i})\n" for i in range(12))
        (self.root / "old.py").write_text("# noqa\n" + block)
        (self.root / "test.flow").write_text("test.skip('pending')\n" + block)
        self.commit()
        self.review["commit"] = self.git_head()
        (self.root / "old.py").write_text("uncommitted()")
        leads = self.scan("-S")
        self.assertIn("Repeated blocks · 1", leads)
        self.assertIn("old.py:2", leads)
        self.assertIn("test.flow:2", leads)
        self.assertIn("Suppression markers · 1", leads)
        self.assertIn("Skipped or focused test markers · 1", leads)
        self.assertIn("2 commits", leads)
        self.assertNotIn("value_", leads)
        self.assertIn("complexity unmeasured", leads)
        self.assertFalse(self.report.exists())
        self.assertFalse(self.outcome.exists())
        report, outcome = self.score()
        self.assertIn("Repeated blocks · 1", report)
        self.assertEqual(outcome, "OK")

    def test_imports_alone_are_not_duplicate_logic(self):
        imports = "".join(f"import pkg_{i}\n" for i in range(10))
        for name in ("old.py", "test.flow"):
            (self.root / name).write_text(imports + "def run():\n")
        self.commit()
        self.review["commit"] = self.git_head()
        self.assertIn("Repeated blocks · 0", self.scan())

    def test_optional_complexity_is_scoped_to_supported_paths(self):
        code = "def decide(value):\n" + "".join(f"    if value == {i}: return {i}\n" for i in range(16))
        (self.root / "old.py").write_text(code)
        self.commit()
        self.review["commit"] = self.git_head()
        leads = self.scan()
        if "Lizard unavailable" in leads:
            self.assertIn("complexity unmeasured", leads)
        else:
            self.assertIn("old.py:1", leads)
            self.assertIn("CCN 17", leads)
            self.assertIn("100.0%", leads)
            self.assertIn("test.flow", leads)

    def git_head(self):
        return subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root, text=True).strip()

    def test_complete_clean_tree_passes(self):
        report, outcome = self.score()
        self.assertEqual(outcome, "OK")
        self.assertTrue(report.startswith("## Summary\n"))
        self.assertIn("10.0/10", report)
        self.assertIn("Reviewed commit: " + self.review["commit"], report)

    def test_unchanged_file_counts_once_for_overlap_and_again_for_independent_error(self):
        self.review["findings"] = [self.risk("complex method", "minor"), self.risk("deep nesting", "severe"),
                                   self.risk("lost error", "minor")]
        (self.root / "old.py").write_text("changed\n" * 100)
        report, outcome = self.score()
        self.assertEqual(outcome, "REPAIR")
        for value in ("9.0/10", "8.0/10", "10.0/10", "old.py:1", "Propagate errors.", "Simulate failure."):
            self.assertIn(value, report)

    def test_tiny_deduction_cannot_round_to_a_pass(self):
        (self.root / "test.flow").write_text("verify()\n" * 500)
        self.commit()
        self.review["commit"] = json.loads(subprocess.check_output(self.command, cwd=self.root))["commit"]
        self.review["findings"] = [self.risk("duplicate rule", "minor")]
        report, outcome = self.score()
        self.assertEqual(outcome, "REPAIR")
        self.assertIn("9.9/10", report.splitlines()[1])

    def test_missing_coverage_invalid_evidence_and_stale_commit_never_pass(self):
        original = self.review
        for change in (dict(tests=""), dict(tests=original["production"]), dict(commit="stale"),
                       dict(findings=[dict(self.risk("lost error", "severe"), fix="")]),
                       dict(findings=[dict(self.risk("lost error", "severe"), line=2)]), dict(findings={})):
            with self.subTest(change=change):
                self.review = {**original, **change}
                self.score(valid=False)


if __name__ == "__main__":
    unittest.main()
