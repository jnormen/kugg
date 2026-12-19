"""Exercise the advisory CI report without a scanner installation or network."""
from contextlib import redirect_stdout
import io
import json
import os
from pathlib import Path
import runpy
import subprocess
import tempfile
import unittest
from unittest.mock import patch

SCRIPT = Path(__file__).resolve().with_name("scan-skills.py")


class AdvisoryReport(unittest.TestCase):
    def test_new_and_reviewed_findings_are_separate_from_coverage(self):
        def scan(args, **kwargs):
            name = Path(args[2]).name
            if name == "failed":
                raise subprocess.TimeoutExpired(args, 120)
            reviewed = "--baseline" in args
            if reviewed:
                self.assertEqual(Path(args[args.index("--baseline") + 1]), baseline)
                self.assertIn("--show-suppressed", args)
            self.assertIn("--no-llm", args)
            data = dict(execution_successful=True, metadata=dict(llm_requested=False, skillspector_version="2.13.0"),
                        issues=[dict(id="E2", severity="HIGH")] if name == "mixed" else [],
                        analysis_completeness=dict(is_complete=name != "partial"),
                        suppressed_count=2 if reviewed else 0)
            Path(args[args.index("--output") + 1]).write_text(json.dumps(data), encoding="utf-8")
            return subprocess.CompletedProcess(args, int(bool(data["issues"])))

        with tempfile.TemporaryDirectory() as work:
            root = Path(work).resolve()
            for name in ("clean", "mixed", "partial", "failed"):
                folder = root / "src/Kugg.Core/Boards/Skills" / name
                folder.mkdir(parents=True)
                (folder / "SKILL.md").touch()
            baseline = root / ".skillspector/Skills/mixed.yaml"
            baseline.parent.mkdir(parents=True)
            baseline.touch()
            summary = root / "summary.md"
            output = io.StringIO()
            previous = Path.cwd()
            try:
                os.chdir(root)
                with patch.dict(os.environ, GITHUB_STEP_SUMMARY=str(summary)), redirect_stdout(output), \
                        patch.object(subprocess, "run", scan):
                    runpy.run_path(str(SCRIPT), run_name="__main__")
            finally:
                os.chdir(previous)
            report = summary.read_text(encoding="utf-8")
            self.assertEqual(report, (root / "artifacts/skill-scan/summary.md").read_text(encoding="utf-8"))
            self.assertIn("| Skills/mixed | Complete | 1 | 2 |", report)
            self.assertIn("| Skills/failed | Failed | — | — |", report)
            self.assertIn("1 new", report)
            self.assertIn("2 reviewed", report)
            self.assertIn("1 partial", report)
            self.assertIn("1 failed", report)
            warnings = [line for line in output.getvalue().splitlines() if line.startswith("::warning")]
            self.assertEqual(3, len(warnings))
            self.assertTrue(any("Skills/mixed" in line and "HIGH E2" in line for line in warnings))
            self.assertTrue(any("Skills/partial" in line and "Partial" in line for line in warnings))
            self.assertTrue(any("Skills/failed" in line and "Failed" in line for line in warnings))


if __name__ == "__main__":
    unittest.main()
