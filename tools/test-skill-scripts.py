"""Offline regression and counterexamples for the packaged helpers. No CLI login or external provider."""
import importlib.util
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[1] / "src/Kugg.Core/Boards"
DETECT = ROOT / "Guidelines/project-stack/detect.py"
CHECKS = ROOT / "Skills/workflow/test-checks/results.py"
CLAIMS = ROOT / "Skills/workflow/pr-approve/evidence.py"
WATCH = ROOT / "Skills/workflow/pr-approve/review_snapshot.py"


class Project(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory(prefix="mixed project ")
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.git("init", "-q")
        self.git("config", "user.email", "test@example.invalid")
        self.git("config", "user.name", "Test")

    def git(self, *args):
        return subprocess.check_output(["git", *args], cwd=self.root, text=True).strip()

    def commit(self):
        self.git("add", ".")
        self.git("-c", "commit.gpgSign=false", "commit", "-qm", "Fixture")
        return self.git("rev-parse", "HEAD")

    def write(self, name, text=""):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
        return path

    def invoke(self, script, *args, error=False):
        result = subprocess.run([sys.executable, "-I", "-B", script, *args], text=True, capture_output=True,
                                cwd=self.root, env=dict(os.environ, KUGG_JOB_DIR=str(self.root)))
        if error:
            self.assertNotEqual(result.returncode, 0)
            self.assertEqual(result.stdout, "")
        else:
            self.assertEqual(result.returncode, 0, result.stderr)
            return json.loads(result.stdout)

    def test_scoped_polyglot_no_execution_and_unknown_projects(self):
        self.write("server/main.zig")
        self.write("global.json", '{"app":"example"}')
        self.write("vendor/other/Cargo.toml")
        self.commit()
        self.assertEqual(self.invoke(DETECT)["stacks"], {})
        for file in ("lib/a.fsproj", "api/go.mod", "tasks/pyproject.toml", "backend/build.gradle.kts",
                     "rust/Cargo.toml", "web/pnpm-lock.yaml", "web/app.tsx"):
            self.write(file)
        for i in range(12):
            self.write(f"web/{i}/package.json", '{"scripts":{"test":"touch DANGER","private":"secret"}}')
        self.write("web/99/package.json", "invalid")
        head = self.commit()
        self.write("web/8/package.json", "invalid")
        result = self.invoke(DETECT, "--path", "web/8/app.ts", "--path", "web/99/app.ts")
        self.assertEqual(result["head"], head)
        self.assertEqual(set(result["stacks"]), {"dotnet", "jvm", "go", "rust", "python", "javascript"})
        js = result["stacks"]["javascript"]
        self.assertEqual(js["more"], 5)
        self.assertEqual(js["scripts"]["web/8/package.json"], ["test"])
        self.assertEqual(js["scripts"]["web/99/package.json"], ["invalid"])
        self.assertNotIn("secret", str(result))
        self.assertFalse((self.root / "DANGER").exists())

    def test_report_loss_and_ambiguous_evidence(self):
        self.write("code.py")
        head = self.commit()
        def receipt(n, text):
            self.write(f"visit-{n}/review.receipt.json", json.dumps(dict(Id="review", Outcome="PASS", Text=text)))
        receipt(1, "Reviewed commit: " + "1"*40)
        receipt(2, f"Tested commit: {head}\nVerified commit: {head}")
        receipt(3, f"Measured commit: {head}")
        receipt(4, f"Details mention {head}")
        claims = self.invoke(CLAIMS, *(f"visit-{i}/review" for i in range(1, 6)))["claims"]
        self.assertFalse(claims["visit-1/review"]["matches"])
        self.assertEqual(claims["visit-2/review"], "absent or ambiguous")
        self.assertTrue(claims["visit-3/review"]["matches"])
        self.assertEqual(claims["visit-4/review"], "absent or ambiguous")
        self.assertEqual(claims["visit-5/review"], "missing")
        self.invoke(CLAIMS, "visit-1/../review", error=True)
        receipt(6, f"Tested commit: {head}\nReviewed commit: unavailable")
        self.assertEqual(self.invoke(CLAIMS, "visit-6/review")["claims"]["visit-6/review"], "absent or ambiguous")

    def test_result_index_discloses_gaps_and_redacts_values(self):
        raw = '<testsuite tests="4"><testcase/><testcase name="secret"><failure>secret</failure></testcase><testcase><skipped/></testcase></testsuite>'
        report = self.invoke(CHECKS, self.write("results.xml", raw))
        self.assertEqual(report["cases"], dict(passed=1, skipped=1, failed=1))
        self.assertEqual(report["inspectOrdinals"], [2])
        self.assertIn("case count mismatch", report["warnings"])
        self.assertNotIn("secret", str(report))
        trx = '<TestRun xmlns="urn:trx"><Results><UnitTestResult outcome="NotExecuted"/></Results></TestRun>'
        self.assertIn("no executed cases", self.invoke(CHECKS, self.write("a.trx", trx))["warnings"])
        self.invoke(CHECKS, self.write("bad.xml", '<!DOCTYPE t><testsuite/>'), error=True)
        self.invoke(CHECKS, self.write("bad.xml", '<testcase>'), error=True)
        explicit = '<testsuite><testcase result="Failed"/></testsuite>'
        self.assertNotIn("passed", self.invoke(CHECKS, self.write("status.xml", explicit))["cases"])
        wrong = '<TestRun><UnitTestResult outcome="Passed"/><ResultSummary outcome="Completed"><Counters total="2" failed="1"/></ResultSummary></TestRun>'
        self.assertIn("case count mismatch", self.invoke(CHECKS, self.write("bad.trx", wrong))["warnings"])


class Observation(unittest.TestCase):
    def test_one_operator_copy_serves_both_review_skills(self):
        standalone = ROOT / "Skills/workflow/pr-feedback/review_snapshot.py"
        self.assertEqual(WATCH.read_bytes(), standalone.read_bytes())

    def setUp(self):
        spec = importlib.util.spec_from_file_location("snapshot", WATCH)
        self.watch = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(self.watch)
        self.github = "https://github.com/acme/cart"
        self.azure = "https://dev.azure.com/acme/demo/_git/cart"
        scope = patch.dict(os.environ, KUGG_REVIEW_SCOPE=self.github + "," + self.azure)
        scope.start()
        self.addCleanup(scope.stop)
        read = patch.object(self.watch, "read")
        self.read = read.start()
        self.addCleanup(read.stop)

    def test_changes_and_incomplete_pages_wake_agent(self):
        url = self.github + "/pull/1"
        def page(*items):
            return {"nodes": list(items), "pageInfo": {"hasNextPage": False}}
        reply = dict(body="pending")
        pr = dict(state="OPEN", isDraft=False, headRefOid="a"*40, reviewDecision=None, reviews=page(), comments=page(),
                  reviewRequests=page(), reviewThreads=page(dict(comments=page(reply))))
        self.read.return_value = {"data": {"repository": {"pullRequest": pr}}}
        first = self.watch.observe(url)
        self.assertEqual(first, self.watch.observe(url))
        reply["body"] = "new request"
        self.assertNotEqual(first, self.watch.observe(url))
        pr["reviewThreads"]["nodes"][0]["comments"]["pageInfo"]["hasNextPage"] = True
        with self.assertRaises(ValueError):
            self.watch.observe(url)
        pr["reviewThreads"] = page()
        del pr["reviewDecision"]
        with self.assertRaises(ValueError):
            self.watch.observe(url)

    def test_azure_vote_and_unknown_scope(self):
        url = self.azure + "/pullrequest/23"
        def observe(vote, threads=None):
            self.read.side_effect = [dict(pullRequestId=23, status="active", reviewers=[dict(vote=vote)],
                                          lastMergeSourceCommit=dict(commitId="a"*40)), dict(value=[] if threads is None else threads, count=0)]
            return self.watch.observe(url)
        self.assertNotEqual(observe(0), observe(10))
        with self.assertRaises(ValueError):
            observe(10, {})
        self.read.reset_mock()
        with self.assertRaises(ValueError):
            self.watch.observe("https://github.com/unrelated/repo/pull/23")
        self.read.assert_not_called()


if __name__ == "__main__":
    unittest.main()
