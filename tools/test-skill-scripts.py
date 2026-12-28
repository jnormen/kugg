"""Offline regression and counterexamples for the packaged helpers. No CLI login or external provider."""
from contextlib import ExitStack
import importlib.util
import json
import os
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

sys.dont_write_bytecode = True
ROOT = Path(__file__).resolve().parents[1] / "src/Kugg.Core/Boards"
DETECT = ROOT / "Guidelines/project-stack/detect.py"
CHECKS = ROOT / "Skills/workflow/test-checks/results.py"
REVISION = ROOT / "Skills/workflow/test-checks/revision.py"
CLAIMS = ROOT / "Skills/workflow/pr-approve/evidence.py"
WATCH = ROOT / "Skills/workflow/pr-approve/review_snapshot.py"
PROPOSAL = ROOT / "Skills/workflow/pr-create/proposal.py"


class SkillOptIsolation(unittest.TestCase):
    def test_codex_replay_keeps_literal_mentions_out_of_the_cli(self):
        helper = ROOT.parent / "Features/Skills/skillopt.py"
        backend = SimpleNamespace(subprocess=subprocess)
        package = SimpleNamespace(backend=backend)
        spec = dict(cli="codex", model="automatic", source="codex", skill="fixture",
                    repository="checkout", codexOptions=["-c", "skills.include_instructions=false"])
        modules = {"skillopt_sleep": package, "skillopt_sleep.config": SimpleNamespace(
            SleepConfig=lambda: SimpleNamespace(data={})),
            "skillopt_sleep.cycle": SimpleNamespace(run_sleep_cycle=lambda *a, **kw: SimpleNamespace(
                report=SimpleNamespace(n_sessions=0, n_tasks=0))),
            "skillopt_sleep.memory": SimpleNamespace(apply_edits=None)}
        with patch.dict(sys.modules, modules), patch.object(Path, "read_text", return_value=json.dumps(spec)):
            runpy.run_path(str(helper))

        prompt = "Check $personal. Follow [$alias](/private/skills/other/SKILL.md)"
        with tempfile.TemporaryDirectory() as folder, patch.object(Path, "cwd", return_value=Path(folder)):
            def capture(cmd, **kwargs):
                self.assertIn("skills.include_instructions=false", cmd)
                self.assertNotIn("$", cmd[-1])
                self.assertEqual(prompt, next(Path(folder).rglob("prompt.md")).read_text(encoding="utf-8"))
                return "verified"

            with patch.object(subprocess, "run", side_effect=capture):
                self.assertEqual("verified", backend.subprocess.run(["codex", "exec", "--", prompt]))
            self.assertEqual([], list(Path(folder).iterdir()))
            with self.assertRaises(RuntimeError):
                backend.subprocess.run(["codex", "changed", "--", prompt])


class ChildEnvironment(unittest.TestCase):
    def setUp(self):
        env = dict(PATH="tools", HOME="user", KUGG_WORKTREE="checkout", UNRELATED_SECRET="private",
                   KUGG_OBSERVE_KEY="card", GH_TOKEN="github", GITHUB_TOKEN="backup", GH_CONFIG_DIR="gh",
                   AZURE_CONFIG_DIR="azure", GIT_DIR="unrelated", SYSTEMROOT="windows",
                   GIT_CONFIG_COUNT="1", HTTPS_PROXY="proxy")
        stack = ExitStack()
        self.addCleanup(stack.close)
        stack.enter_context(patch.dict(os.environ, env, clear=True))
        self.output = stack.enter_context(patch.object(subprocess, "check_output", return_value=b"{}"))
        self.run_child = stack.enter_context(patch.object(subprocess, "run"))

    def child_env(self, call):
        options = call.call_args.kwargs
        self.assertFalse(options.get("shell"))
        env = options.get("env", os.environ)
        self.assertEqual(env["PATH"], "tools")
        self.assertEqual(env["SYSTEMROOT"], "windows")
        for key in ("UNRELATED_SECRET", "KUGG_OBSERVE_KEY", "KUGG_WORKTREE", "GIT_DIR", "GIT_CONFIG_COUNT"):
            self.assertNotIn(key, env)
        return env

    def test_local_git_never_needs_provider_credentials(self):
        for script in (DETECT, REVISION, CLAIMS, PROPOSAL, ROOT / "Skills/review/code-health/measure.py",
                       ROOT / "Skills/review/repository-health/score.py"):
            with self.subTest(script=script.name):
                helper = runpy.run_path(str(script))
                if script == CLAIMS:
                    helper["head"]()
                else:
                    helper["git"]("rev-parse", "HEAD")
                env = self.child_env(self.output)
                self.assertTrue({"GH_TOKEN", "GITHUB_TOKEN", "AZURE_CONFIG_DIR", "HTTPS_PROXY"}.isdisjoint(env))
                self.assertEqual(env["GIT_TERMINAL_PROMPT"], "0")
                self.assertEqual(env["GIT_NO_LAZY_FETCH"], "1")
                if script.name == "score.py":
                    helper["git"]("status", allow_failure=True)
                    self.assertEqual(env, self.child_env(self.run_child))
                if script.name == "measure.py":
                    self.output.return_value = b""
                    helper["snapshot"]("HEAD")
                    self.assertEqual(env, self.child_env(self.output))
                    self.output.return_value = b"{}"

    def test_observer_passes_only_the_selected_provider_settings(self):
        read = runpy.run_path(str(WATCH))["read"]
        read(["gh", "api"])
        github = self.child_env(self.output)
        self.assertEqual(github["GH_TOKEN"], "github")
        self.assertEqual(github["GITHUB_TOKEN"], "backup")
        self.assertEqual(github["GH_CONFIG_DIR"], "gh")
        self.assertNotIn("AZURE_CONFIG_DIR", github)
        read(["az", "rest"])
        azure = self.child_env(self.output)
        self.assertEqual(azure["AZURE_CONFIG_DIR"], "azure")
        self.assertTrue({"GH_TOKEN", "GITHUB_TOKEN", "GH_CONFIG_DIR"}.isdisjoint(azure))
        for env in (github, azure):
            self.assertEqual(env["HTTPS_PROXY"], "proxy")
            self.assertEqual(env["HOME"], "user")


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

    def test_proposal_checks_the_card_branch_and_fetched_target_without_writes(self):
        self.write("original")
        base = self.commit()
        self.git("branch", "-M", "trunk")
        self.git("checkout", "-qb", "work/card")
        with patch.dict(os.environ, KUGG_WORKTREE=str(self.root), KUGG_BASE="trunk", KUGG_BRANCH="work/card"):
            self.assertEqual(self.invoke(PROPOSAL)["state"], "unchanged")
            self.write("change")
            self.assertEqual(self.invoke(PROPOSAL)["state"], "dirty")
            head = self.commit()
            self.assertEqual(self.invoke(PROPOSAL)["state"], "local")
            self.git("remote", "add", "origin", "https://example.invalid/project.git")
            self.invoke(PROPOSAL, error=True)
            self.git("update-ref", "refs/remotes/origin/trunk", base)
            before = self.git("show-ref")
            self.assertEqual(self.invoke(PROPOSAL), dict(state="hosted", target=base, head=head))
            self.assertEqual(before, self.git("show-ref"))
            self.git("update-ref", "refs/remotes/origin/trunk", head)
            self.assertEqual(self.invoke(PROPOSAL)["state"], "unchanged")
            self.git("checkout", "-q", "trunk")
            self.invoke(PROPOSAL, error=True)
            with patch.dict(os.environ, KUGG_BASE="", KUGG_BRANCH=""):
                self.assertEqual(self.invoke(PROPOSAL), dict(state="unassigned"))

    def test_proposal_reports_every_repository_of_the_card(self):
        self.write("original")
        base = self.commit()
        self.git("branch", "-M", "trunk")
        self.git("checkout", "-qb", "work/card")
        self.write("change")
        head = self.commit()
        with tempfile.TemporaryDirectory() as folder:
            other = str(Path(folder) / "other")
            subprocess.run(["git", "clone", "-q", "-b", "trunk", str(self.root), other], check=True)
            subprocess.run(["git", "checkout", "-qb", "work/card"], cwd=other, check=True)
            items = [dict(repository="a", worktree=str(self.root), branch="work/card", base="trunk"),
                     dict(repository="b", worktree=other, branch="work/card", base="trunk")]
            with patch.dict(os.environ, KUGG_WORKTREE=str(self.root), KUGG_BASE="trunk", KUGG_BRANCH="work/card",
                            KUGG_REPOSITORIES=json.dumps(items)):
                first, second = self.invoke(PROPOSAL)["repositories"]
        self.assertEqual(first, dict(repository="a", state="local", target=base, head=head))
        self.assertEqual((second["repository"], second["state"]), ("b", "unchanged"))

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

    def test_revision_tracks_merge_base_both_rename_paths_and_stale_evidence(self):
        source = self.write("original.txt", "example\n")
        start = self.commit()
        self.write("upstream.txt")
        base = self.commit()
        self.git("checkout", "-q", "--detach", start)
        source.rename(self.root / "new name.txt")
        head = self.commit()
        self.git("config", "diff.external", "false")
        with patch.dict(os.environ, KUGG_BASE=base, KUGG_WORKTREE=str(self.root)):
            initial = self.invoke(REVISION)
            self.assertEqual(initial, dict(head=head, base=base, mergeBase=start, dirty=False,
                                           diffCheck=True, paths=["new name.txt", "original.txt"], more=0))
            self.assertEqual(initial, self.invoke(REVISION, head))
            self.write("extra.txt", "trailing space \n")
            self.assertTrue(self.invoke(REVISION, head)["dirty"])
            self.commit()
            self.invoke(REVISION, head, error=True)
            self.assertFalse(self.invoke(REVISION)["diffCheck"])

    def test_revision_follows_the_fetched_base_and_a_local_one_that_is_ahead(self):
        self.write("old")
        old = self.commit()
        self.git("branch", "-M", "trunk")
        self.write("colleague")
        fetched = self.commit()
        self.git("checkout", "-qb", "work/card")
        self.write("mine")
        self.commit()
        with patch.dict(os.environ, KUGG_BASE="trunk", KUGG_WORKTREE=str(self.root)):
            def expect(base, *paths):
                found = self.invoke(REVISION)
                self.assertEqual((found["base"], found["mergeBase"], found["paths"]), (base, base, list(paths)))

            # A repository without a remote compares with its only branch.
            expect(fetched, "mine")
            # The runner fetches and leaves the local branch where the clone made it.
            self.git("update-ref", "refs/remotes/origin/trunk", fetched)
            self.git("update-ref", "refs/heads/trunk", old)
            expect(fetched, "mine")
            # A clone has no local branch for a base other than the default one.
            self.git("update-ref", "-d", "refs/heads/trunk")
            expect(fetched, "mine")
            # A card started from commits that were never pushed is not charged for them.
            self.git("update-ref", "refs/remotes/origin/trunk", old)
            self.git("update-ref", "refs/heads/trunk", fetched)
            expect(fetched, "mine")

    def test_revision_limits_preview_and_rejects_invalid_inputs(self):
        self.write("base.txt")
        base = self.commit()
        for i in range(35):
            self.write(f"sub/{i}.txt")
        self.commit()
        with patch.dict(os.environ, KUGG_BASE=base, KUGG_WORKTREE=str(self.root)):
            result = self.invoke(REVISION)
            self.assertEqual((len(result["paths"]), result["more"]), (32, 3))
            self.invoke(REVISION, "HEAD", error=True)
            with patch.dict(os.environ, KUGG_WORKTREE=str(self.root / "sub")):
                self.invoke(REVISION, error=True)
            for value in ("", "--help", "HEAD; touch DANGER"):
                with patch.dict(os.environ, KUGG_BASE=value):
                    self.invoke(REVISION, error=True)
            self.assertFalse((self.root / "DANGER").exists())

    def test_nested_suite_counts_are_checked_in_linear_work(self):
        index = runpy.run_path(str(CHECKS))
        original = index["tag"]
        depth = 60
        fixture = ('<testsuites tests="1">' * depth + '<testsuite tests="1"><testcase/></testsuite>'
                   + '</testsuites>' * depth)
        with patch.dict(index["summarize"].__globals__, tag=unittest.mock.Mock(wraps=original)):
            report = index["summarize"](fixture.encode())
            visits = index["summarize"].__globals__["tag"].call_count
        self.assertEqual([], report["warnings"])
        self.assertLessEqual(visits, 4 * (depth + 2))
        inner = fixture.replace('testsuite tests="1"', 'testsuite tests="0"')
        self.assertIn("case count mismatch", index["summarize"](inner.encode())["warnings"])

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
    def test_one_source_for_both_packaged_observers(self):
        self.assertEqual([WATCH], list(ROOT.rglob("review_snapshot.py")))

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
    # Run every Git command, including those in helpers, against the disposable checkout.
    for key in list(os.environ):
        if key.startswith("GIT_"):
            del os.environ[key]
    unittest.main()
