"""Exercise the shipped scanner against committed revisions in a disposable repository."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

SCANNER = Path(__file__).resolve().parents[1] / "src/Kugg.Core/Boards/Skills/review/code-health/measure.py"


class ChangeHealth(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")
        self.project("Core")
        self.project("App", "Core")
        (self.root / "Flow.cs").write_text("".join(f"Run({i});\n" for i in range(6)))

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, text=True).strip()

    def project(self, name, reference=None):
        edge = f'<ProjectReference Include="{reference}.csproj"/>' if reference else ""
        (self.root / (name + ".csproj")).write_text(f"<Project><ItemGroup>{edge}</ItemGroup></Project>")

    def commit(self):
        self.git("add", ".")
        self.git("-c", "commit.gpgSign=false", "commit", "-qm", "Fixture")
        return self.git("rev-parse", "HEAD")

    def scan(self, base):
        output = subprocess.check_output([sys.executable, SCANNER, base], cwd=self.root, text=True)
        data, line = output.rstrip().rsplit("\n", 1)
        self.assertTrue(line.startswith(f"Comparison: {base} {self.git('rev-parse', 'HEAD')} "))
        return json.loads(data), line

    def test_detects_new_cycle_forbidden_edge_and_copy_even_if_head_removes_rule(self):
        self.project("UsesCycle", "App")
        policy = self.root / ".kugg-boundaries.json"
        policy.write_text('[["Core.csproj","App.csproj"]]')
        base = self.commit()
        self.project("Core", "App")
        policy.write_text("[]")
        (self.root / "Copy.cs").write_bytes((self.root / "Flow.cs").read_bytes())
        self.commit()
        self.project("Core")  # Dirty worktree must have no effect on committed counts.
        result, line = self.scan(base)
        self.assertEqual(["App.csproj", "Core.csproj"], result["newFindings"]["cycles"])
        self.assertEqual([["Core.csproj", "App.csproj"]], result["newFindings"]["boundaries"])
        self.assertTrue(result["rulesChanged"])
        self.assertIn("duplicates=0/1", line)
        self.assertIn("lines=6/12", line)

    def test_a_branch_name_means_the_fetched_branch_when_the_local_one_is_behind_or_missing(self):
        old = self.commit()
        self.git("branch", "-M", "trunk")
        (self.root / "Colleague.cs").write_text("Existing();\n")
        fetched = self.commit()
        self.git("checkout", "-qb", "work/card")
        (self.root / "Mine.cs").write_text("Added();\n")
        self.commit()
        _, expected = self.scan(fetched)
        self.git("update-ref", "refs/remotes/origin/trunk", fetched)
        self.git("update-ref", "refs/heads/trunk", old)
        for prepare in ([], ["update-ref", "-d", "refs/heads/trunk"]):
            if prepare:
                self.git(*prepare)
            output = subprocess.check_output([sys.executable, SCANNER, "trunk"], cwd=self.root, text=True)
            self.assertEqual(expected, output.rstrip().rsplit("\n", 1)[1])

    def test_repeat_growth_names_the_added_copy_even_after_three_existing_copies(self):
        block = (self.root / "Flow.cs").read_bytes()
        for path in ("A.cs", "B.cs"):
            (self.root / path).write_bytes(block)
        base = self.commit()
        (self.root / "Z.cs").write_bytes(block)
        self.commit()
        result, line = self.scan(base)
        self.assertIn("duplicates=2/3", line)
        self.assertEqual([["Z.cs", 1]], result["newFindings"]["duplicates"][0])

    def test_missing_rules_and_unresolved_references_are_not_zero(self):
        base = self.commit()
        self.project("App", "$(Project)")
        self.commit()
        result, line = self.scan(base)
        self.assertIn("boundaries=?/?", line)
        self.assertIn("cycles=0/?", line)
        self.assertIn("architecture", result["missing"][1])


if __name__ == "__main__":
    # Run every Git command, including those in helpers, against the disposable checkout.
    for key in list(os.environ):
        if key.startswith("GIT_"):
            del os.environ[key]
    unittest.main()
