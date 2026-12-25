"""Black-box controls for the repository reviewer using a disposable committed tree."""
from importlib.util import find_spec
import json
import os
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
                           other="", summary="Reviewed the entire tree.", evidence="Read both files.", findings=[],
                           complexity="Direct reading of each entry point and its control flow.",
                           cohesion="One production operation and one separate verification.",
                           checks=[dict(file=self.source, line=1, anchor="run", challenge="Can a call be skipped?", evidence="Caller invokes run once."),
                                   dict(file=ids["test.flow"], line=1, anchor="verify", challenge="Does verify ever run?", evidence="Fixture runs verify directly.")])

    def git(self, *args):
        subprocess.check_call(["git", *args], cwd=self.root)

    def commit(self):
        self.git("add", ".")
        self.git("-c", "commit.gpgSign=false", "commit", "-qm", "Fixture")

    def score(self, valid=True):
        result = subprocess.run(self.command + ["--report", self.report, "--perfect", "OK", "--below", "REPAIR"],
                                cwd=self.root, input=json.dumps(self.review).encode(), capture_output=True)
        if not valid:
            self.assertEqual(result.returncode, 1)
            self.assertTrue(result.stderr.startswith(b"Review incomplete:"), result.stderr)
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

    def test_delivery_requires_real_evidence_for_each_changed_checkout(self):
        with tempfile.TemporaryDirectory() as folder:
            card = Path(folder)
            other = card / "other"
            self.git("clone", "-q", ".", str(other))
            repos = [dict(repository=name, worktree=str(path), base="start")
                     for name, path in [("first", self.root), ("second", other)]]
            for item in repos:
                subprocess.check_call(["git", "branch", "start", "HEAD~1"], cwd=item["worktree"])
            env = dict(os.environ, KUGG_REPOSITORIES=json.dumps(repos))
            evidence = []
            for item in repos:
                source = dict(self.review, repository=item["repository"], context="rules")
                result = subprocess.check_output(self.command + ["--plan", "--card-dir", card], env=env,
                                                 cwd=item["worktree"], input=json.dumps(source).encode())
                evidence.append(dict(source, plan=json.loads(result)["plan"]))

            def deliver(data):
                return subprocess.run(self.command + ["--deliver", "--report", self.report, "--card-dir", card,
                                                      "--perfect", "OK", "--below", "REPAIR", "--since-base"],
                                      cwd=self.root, env=env, input=json.dumps(data).encode(), capture_output=True)

            for bad in [["PASS"], evidence[:1], [evidence[0]] * 2, [evidence[0], dict(evidence[1], context="stale")]]:
                self.outcome.write_text("OK")
                self.assertNotEqual(0, deliver(bad).returncode)
                self.assertFalse(self.outcome.exists())
                self.assertFalse(list(card.glob("review-history*.json")))
            # Same HEAD in two repositories requires explicit IDs. A changed assignment cannot reuse a plan.
            self.assertNotEqual(0, deliver([dict(part, repository=None) for part in evidence]).returncode)
            env["KUGG_REVIEW_CONTEXT"] = "different"
            self.assertNotEqual(0, deliver(evidence).returncode)
            del env["KUGG_REVIEW_CONTEXT"]
            for part in evidence:
                part["checks"] = [dict(check) for check in part["checks"]]
                part["checks"][0]["anchor"] = "run()"
                del part["checks"][0]["line"]
            evidence[0]["checks"][0]["anchor"] = "missing"
            self.assertNotEqual(0, deliver(evidence).returncode)
            evidence[0]["checks"][0]["anchor"] = "run()"
            result = deliver(evidence)
            self.assertEqual(0, result.returncode, result.stderr)
            self.assertEqual("OK", self.outcome.read_text())
            self.assertEqual(2, self.report.read_text().count("Reviewed commit:"))
            self.assertEqual(2, len(list(card.glob("review-history*.json"))))

    def test_local_scan_finds_committed_repetition_and_markers_without_deducting(self):
        block = "".join(f"verify(value_{i})\n" for i in range(12))
        (self.root / "old.py").write_text("# noqa\n" + block)
        (self.root / "test.flow").write_text("test.skip('pending')\n" + block)
        self.commit()
        self.review["commit"] = self.git_head()
        self.review["checks"][0].update(anchor="noqa", challenge="Which lint warning is silenced?", evidence="No rule is specified.")
        self.review["checks"][1].update(anchor="test.skip", challenge="Is this test skipped?", evidence="Skip marker on line one.")
        (self.root / "old.py").write_text("uncommitted()")
        leads = self.scan("-S")
        self.assertIn("Repeated blocks · 1", leads)
        self.assertIn("old.py:2", leads)
        self.assertIn("test.flow:2", leads)
        self.assertIn("Suppression markers · 1", leads)
        self.assertIn("Skipped or focused test markers · 1", leads)
        self.assertIn("2 commits", leads)
        self.assertNotIn("value_", leads)
        data = json.loads(subprocess.check_output(self.command + ["--details"], cwd=self.root,
                          input=json.dumps(self.review).encode()))
        repeats = data["files"][self.review["tests"]]["repeats"]
        self.assertEqual(repeats, [dict(line=2, original=self.source, originalLine=2)])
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
        if find_spec("lizard") is None:
            self.assertIn("Lizard unavailable", leads)
            self.assertIn("complexity unmeasured", leads)
        else:
            self.assertIn("old.py:1", leads)
            self.assertIn("CCN 17", leads)
            self.assertIn("100.0%", leads)
            self.assertIn("test.flow", leads)

    def git_head(self):
        return subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=self.root, text=True).strip()

    def test_inventory_and_empty_findings_are_not_review_evidence(self):
        original = self.review
        one, two = original["checks"]
        for change in (dict(checks=[]), dict(checks=[one]), dict(checks=[one, one, two]),
                       dict(checks=[one, dict(two, line=2)]), dict(checks=[one, dict(two, evidence="")]),
                       dict(checks=[one, dict(two, evidence=one["evidence"])]),
                       dict(checks=[one, dict(two, anchor="run")]),
                       dict(checks=[one, dict(two, challenge="")]),
                       dict(checks=[one, dict(two, challenge=two["evidence"])]),
                       dict(complexity=""), dict(cohesion=""), dict(other=original["tests"], tests="", reason="ignore")):
            with self.subTest(change=change):
                self.review = {**original, **change}
                self.score(valid=False)

    def test_bad_batch_arguments_invalidate_the_previous_outcome(self):
        self.score()
        result = subprocess.run(self.command + ["--report", self.report, "--perfect", "OK", "--below", "REPAIR",
                                                "--batch"], cwd=self.root, capture_output=True)
        self.assertEqual(result.returncode, 2)
        self.assertFalse(self.outcome.exists())

    def test_invalid_rerun_cannot_leave_an_old_perfect_outcome(self):
        self.score()
        self.review["commit"] = "stale"
        self.score(valid=False)

    def test_aggregate_evidence_cannot_hide_a_missing_batch_or_an_unresolved_file(self):
        self.review["checks"][0]["unresolved"] = True
        self.score(valid=False)
        self.review.pop("checks")
        self.score(valid=False)

    def test_details_account_for_every_source_and_every_lead(self):
        (self.root / "old.py").write_text("# noqa\n" * 7 + "def a(): pass\ndef b(): pass\n")
        self.commit()
        self.review["commit"] = self.git_head()
        for flags in ([], ["-S"]):
            data = json.loads(subprocess.check_output([sys.executable, "-I", "-B", *flags, SCRIPT, "--details"],
                              cwd=self.root, input=json.dumps(self.review).encode()))
            self.assertEqual(len(data["files"]), 2)
            source = data["files"][str(self.source)]
            self.assertEqual(source["suppressions"], list(range(1, 8)))
            self.assertEqual(data["commit"], self.git_head())
            if flags:
                self.assertIsNone(source["functions"])
                self.assertIsNone(source["cohesion"])
            elif source["cohesion"] is not None:
                self.assertEqual(source["cohesion"][0]["components"], 2)

    def test_cohesion_distinguishes_shared_state_and_calls_from_unrelated_logic(self):
        examples = {"cs": "class Box { int n; void A(){ n++; } void B(){ A(); } int C(){ return n; } void D(){} }",
                    "js": "class Box { a(){ this.n++; } b(){ this.a(); } c(){ return this.n; } d(){} }",
                    "py": "class Box:\n def a(self): self.n+=1\n def b(self): self.a()\n def c(self): return self.n\n def d(self): pass\n"}
        for ext, code in examples.items():
            (self.root / ("Box." + ext)).write_text(code)
        self.commit()
        data = dict(commit=self.git_head(), production="1-5", tests="", other="")
        result = json.loads(subprocess.check_output(self.command + ["--details"], cwd=self.root,
                            input=json.dumps(data).encode()))
        by_path = {item["path"]: item["cohesion"] for item in result["files"].values()}
        for ext, grammar in (("cs", "c_sharp"), ("js", "javascript"), ("py", "python")):
            with self.subTest(ext=ext):
                units = by_path["Box." + ext]
                if find_spec("tree_sitter") and find_spec("tree_sitter_" + grammar):
                    self.assertEqual(units, [dict(line=1, methods=4, components=2)])
                else:
                    self.assertIsNone(units)

    def test_exported_javascript_declarations_participate_in_module_cohesion(self):
        (self.root / "sample.mjs").write_text(
            "export function first() {}\nexport const second = () => first();\nexport function third() {}\n")
        (self.root / "links.js").write_text("export {first, third} from './sample.mjs';\n")
        self.commit()
        data = dict(commit=self.git_head(), production="1-4", tests="", other="")
        result = json.loads(subprocess.check_output(self.command + ["--details"], cwd=self.root,
                            input=json.dumps(data).encode()))
        by_path = {item["path"]: item["cohesion"] for item in result["files"].values()}
        available = find_spec("tree_sitter") and find_spec("tree_sitter_javascript")
        self.assertEqual(by_path["links.js"], [] if available else None)
        self.assertEqual(by_path["sample.mjs"], [dict(line=1, methods=3, components=2)] if available else None)

    def test_syntax_error_and_no_eligible_group_are_distinguishable(self):
        (self.root / "old.py").write_text("class Broken(\n")
        (self.root / "simple.py").write_text("def one(): pass\n")
        self.commit()
        data = dict(commit=self.git_head(), production="1-3", tests="", other="")
        result = json.loads(subprocess.check_output(self.command + ["--details"], cwd=self.root,
                            input=json.dumps(data).encode()))
        by_path = {item["path"]: item["cohesion"] for item in result["files"].values()}
        self.assertIsNone(by_path["old.py"])
        self.assertIsNone(by_path["test.flow"])
        available = find_spec("tree_sitter") and find_spec("tree_sitter_python")
        self.assertEqual(by_path["simple.py"], [] if available else None)

    def test_exclusions_need_a_reason_for_each_file(self):
        item = self.review["checks"].pop()
        self.review.update(tests="", other=str(item["file"]), reason="No sources")
        self.score(valid=False)
        self.review["exclusions"] = [dict(file=item["file"], kind="generated", reason="Generated test data")]
        self.assertIn("Generated test data", self.score()[0])
        self.review["exclusions"][0]["kind"] = "untested"
        self.score(valid=False)

    def test_batches_merge_only_on_the_inventory_revision(self):
        batch = self.root / "batch.json"
        def send(commit):
            batch.write_text(json.dumps(dict(commit=commit, checks=[check], findings=[self.risk("lost error", "minor")])))
            return subprocess.run(self.command + ["--report", self.report, "--batch", batch,
                                  "--perfect", "OK", "--below", "REPAIR"], cwd=self.root, capture_output=True,
                                  input=json.dumps(self.review).encode())
        check = self.review["checks"].pop()
        result = send(self.review["commit"])
        self.assertEqual(result.returncode, 0, result.stderr)
        self.assertEqual(self.outcome.read_text(), "REPAIR")
        self.assertIn(check["evidence"], self.report.read_text(encoding="utf-8"))
        self.assertNotEqual(send("stale").returncode, 0)
        self.assertFalse(self.outcome.exists())

    def test_previous_revision_can_be_measured_but_not_approved(self):
        commit = subprocess.check_output(["git", "rev-parse", "HEAD~"], cwd=self.root, text=True).strip()
        command = self.command + ["--revision", commit]
        data = dict(commit=commit, production="1", tests="", other="")
        result = json.loads(subprocess.check_output(command + ["--details"], cwd=self.root, input=json.dumps(data).encode()))
        self.assertEqual(commit, result["commit"])
        self.assertEqual(list(result["files"]), ["1"])
        result = subprocess.run(command + ["--report", self.report, "--perfect", "OK", "--below", "REPAIR"],
                                cwd=self.root, input=json.dumps(self.review).encode(), capture_output=True)
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse(self.outcome.exists())

    def test_complete_clean_tree_passes(self):
        report, outcome = self.score()
        self.assertEqual(outcome, "OK")
        self.assertTrue(report.startswith("## Summary\n"))
        self.assertIn("10.0/10", report)
        for check in self.review["checks"]:
            self.assertIn(check["evidence"], report)
        self.assertIn(self.review["cohesion"], report)
        self.assertIn(self.review["complexity"], report)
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


class JobRepositories(unittest.TestCase):
    """The repositories of one job, each with a line from before the job and one the job added."""

    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()
        self.card = self.root / "card"
        self.card.mkdir()
        self.report, self.outcome = self.card / "health.md", self.card / "health.md.outcome"
        self.items = [self.repository(name) for name in ("api", "web", "docs")]
        self.change("api")
        self.change("web")

    def git(self, name, *args):
        return subprocess.check_output(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid",
                                        "-c", "commit.gpgSign=false", *args], cwd=self.root / name).decode().strip()

    def repository(self, name):
        (self.root / name).mkdir()
        self.git(name, "init", "-q", "-b", "main")
        self.change(name)
        self.git(name, "switch", "-q", "-c", "workspace/job")
        return dict(repository="example.test/" + name, worktree=str(self.root / name), base="main", branch="workspace/job")

    def change(self, name):
        with (self.root / name / "run.py").open("a") as source:
            source.write("run()\n")
        self.git(name, "add", ".")
        self.git(name, "commit", "-qm", "Change")

    def run_score(self, name, review, *args):
        return subprocess.run([sys.executable, "-I", "-B", SCRIPT, "--card-dir", self.card, *args], cwd=self.root / name,
                              env=dict(os.environ, KUGG_REPOSITORIES=json.dumps(self.items)),
                              input=json.dumps(review).encode(), capture_output=True)

    def risk(self):
        return dict(file=1, line=1, kind="lost error", severity="minor", impact="Hidden.", fix="Raise.", verify="Fail it.")


class SeveralRepositories(JobRepositories):
    """A job that changed several repositories gets one outcome that covers all of them."""

    def score(self, name, findings=(), resolutions=None):
        review = dict(commit=self.git(name, "rev-parse", "HEAD"), production="1", tests="", other="",
                      summary=f"Read {name}.", evidence="Read the file.", findings=list(findings), complexity="One call.",
                      cohesion="One operation.", resolutions=resolutions or {},
                      checks=[dict(file=1, line=1, anchor="run", challenge="Can a call be skipped?", evidence=f"{name} calls run.")])
        planned = self.run_score(name, review, "--plan")
        self.assertEqual(planned.returncode, 0, planned.stderr)
        plan = json.loads(planned.stdout)
        result = self.run_score(name, dict(review, plan=plan["plan"]), "--report", self.report, "--perfect", "PASS", "--below", "CHANGES")
        self.assertEqual(result.returncode, 0, result.stderr)
        return plan, result.stdout.decode()

    def test_no_outcome_until_every_changed_repository_is_reviewed(self):
        _, said = self.score("api")
        self.assertFalse(self.outcome.exists())
        self.assertIn("example.test/web", said)
        self.assertNotIn("example.test/docs", said)
        self.score("web")
        self.assertEqual(self.outcome.read_text(), "PASS")
        report = self.report.read_text(encoding="utf-8")
        for name in ("api", "web"):
            self.assertIn("Read " + name, report)
            self.assertIn("Reviewed commit: " + self.git(name, "rev-parse", "HEAD"), report)

    def test_a_finding_in_either_repository_decides(self):
        self.score("api", [self.risk()])
        self.score("web")
        self.assertEqual(self.outcome.read_text(), "CHANGES")

    def test_a_review_of_an_earlier_commit_does_not_count(self):
        self.score("api")
        self.change("api")
        _, said = self.score("web")
        self.assertFalse(self.outcome.exists())
        self.assertIn("example.test/api", said)
        self.score("api")
        self.assertEqual(self.outcome.read_text(), "PASS")

    def test_each_repository_keeps_its_own_open_findings(self):
        self.score("api", [self.risk()])
        plan, _ = self.score("web")
        self.assertFalse(plan["prior"])
        plan, _ = self.score("api", resolutions={"1": "The error is raised in run.py:1."})
        self.assertEqual(plan["prior"]["1"]["kind"], "lost error")
        self.assertEqual(self.outcome.read_text(), "PASS")


class ProblemsFromBefore(JobRepositories):
    """With --since-base only what the job introduced or made worse decides the outcome."""

    def setUp(self):
        super().setUp()
        self.items = self.items[:1]

    def attempt(self, findings, *flags, name="api"):
        review = dict(commit=self.git(name, "rev-parse", "HEAD"), production="1", tests="", other="",
                      summary="Read it.", evidence="Read the file.", findings=findings, complexity="One call.",
                      cohesion="One operation.",
                      checks=[dict(file=1, line=1, anchor="run", challenge="Can a call be skipped?", evidence=f"{name} calls run.")])
        plan = json.loads(self.run_score(name, review, "--plan").stdout)
        review["resolutions"] = {number: "Checked again." for number in plan["prior"]}
        return self.run_score(name, dict(review, plan=plan["plan"]), "--report", self.report,
                              "--perfect", "PASS", "--below", "CHANGES", *flags)

    def before(self, **changes):
        return dict(self.risk(), before={**dict(path="run.py", line=1, reason="No caller changed."), **changes})

    def decided(self, findings, *flags, name="api"):
        result = self.attempt(findings, *flags, name=name)
        self.assertEqual(result.returncode, 0, result.stderr)
        return self.outcome.read_text() if self.outcome.exists() else None

    def test_an_old_problem_is_reported_and_scored_but_does_not_stop_the_change(self):
        self.assertEqual(self.decided([self.before()], "--since-base"), "PASS")
        report = self.report.read_text(encoding="utf-8")
        self.assertIn("9.5/10", report)
        self.assertIn("## Older problems", report)
        self.assertIn("No caller changed.", report)
        self.assertNotIn("## Findings", report)

    def test_a_new_problem_stops_the_change_beside_an_old_one(self):
        new = dict(self.risk(), line=2)
        self.assertEqual(self.decided([self.before(), new], "--since-base"), "CHANGES")

    def test_a_problem_without_proof_of_its_age_stops_the_change(self):
        self.assertEqual(self.decided([self.risk()], "--since-base"), "CHANGES")

    def test_an_overlapping_new_problem_is_not_hidden_by_an_old_one(self):
        old, new = dict(self.before(), kind="long method", severity="severe"), dict(self.risk(), kind="deep nesting")
        self.assertEqual(self.decided([old, new], "--since-base"), "CHANGES")
        self.assertIn("## Findings", self.report.read_text(encoding="utf-8"))

    def test_boards_that_require_a_perfect_score_still_do(self):
        self.assertEqual(self.decided([self.before()]), "CHANGES")

    def test_an_unproven_claim_of_age_gives_no_outcome(self):
        for finding in (self.before(line=2), self.before(line=0), self.before(path="missing.py"), self.before(reason=""),
                        dict(self.risk(), before="yes")):
            with self.subTest(finding=finding):
                result = self.attempt([finding], "--since-base")
                self.assertEqual(result.returncode, 1)
                self.assertIn(b"Review incomplete:", result.stderr)
                self.assertFalse(self.outcome.exists())

    def test_a_line_the_job_edited_is_not_old(self):
        (self.root / "api" / "run.py").write_text("run(now)\nrun()\n")
        self.git("api", "commit", "-qam", "Edit")
        self.assertEqual(self.attempt([self.before()], "--since-base").returncode, 1)

    def test_without_a_base_no_problem_counts_as_old(self):
        self.items[0]["base"] = "gone"
        self.assertEqual(self.attempt([self.before()], "--since-base").returncode, 1)
        self.assertEqual(self.decided([self.risk()], "--since-base"), "CHANGES")

    def test_an_old_problem_may_have_moved(self):
        self.git("api", "mv", "run.py", "start.py")
        self.git("api", "commit", "-qm", "Move")
        self.assertEqual(self.decided([self.before()], "--since-base"), "PASS")

    def test_old_problems_in_two_repositories_do_not_stop_the_job(self):
        self.items = [self.items[0], dict(self.items[0], repository="example.test/web", worktree=str(self.root / "web"))]
        self.assertIsNone(self.decided([self.before()], "--since-base"))
        self.assertEqual(self.decided([self.before()], "--since-base", name="web"), "PASS")
        self.assertEqual(self.decided([self.risk()], "--since-base", name="web"), "CHANGES")
        self.assertEqual(self.decided([self.before()], "--since-base"), "CHANGES")


if __name__ == "__main__":
    # Run every Git command, including those in helpers, against the disposable checkout.
    for key in list(os.environ):
        if key.startswith("GIT_"):
            del os.environ[key]
    unittest.main()
