"""P0 cases 7–9. Challenge a green dispatcher feature with an independent target change."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from bug_agent import regression
from bug_pair import dispatcher, start_card, verify_checkout, wait_for
from factory import Factory, ROOT, clean_env, git, require
from planned import FEATURE, check_cli, run as control

SNAPSHOT = '''class Snapshot(dict):
    def __setitem__(self, key, value):
        raise TypeError("read-only snapshot")


'''
PREFIX = [("intake", "ACCEPT"), ("triage", "STORY"), ("spec", "READY_TO_BUILD"),
          ("prepare", "PASS"), ("build", "completed")]
REVIEW = [("acceptance", "ROUTINE"), ("review-change", "PASS"), ("docs", "UNCHANGED"),
          ("pr", "completed"), ("approve", "APPROVED")]


def target_check(repo, case, *, delivered=False):
    if case == "conflict":
        command = [sys.executable, "-B", "service.py", "probe", "order", "5", "59"]
        for flags in ([[], ["--pending"]] if delivered else [[]]):
            raw = subprocess.check_output(command + flags, cwd=repo, env=clean_env(), timeout=15)
            keys = list(json.loads(raw))
            require(keys == sorted(keys) and "count" in keys and ("pending" in keys) == bool(flags), keys)
    else:
        script = 'import service; row = service.probe("copy", 3, 60, False); row["pending"] = 1'
        result = subprocess.run([sys.executable, "-B", "-c", script], cwd=repo, env=clean_env(),
                                text=True, capture_output=True, timeout=15)
        require(result.returncode == 1 and "TypeError: read-only snapshot" in result.stderr, result)


def advance(repo, case):
    path = repo / "service.py"
    if case == "conflict":
        code = path.read_text().replace('in sys.argv[5:])))', 'in sys.argv[5:]), sort_keys=True))')
    else:
        code = path.read_text().replace("def probe(", SNAPSHOT + "def probe(")
        code = code.replace('return {"label"', 'return Snapshot({"label"').replace("in items)}", "in items)})")
    path.write_text(code)
    git(repo, "commit", "-qm", "Sort output" if case == "conflict" else "Protect the snapshot", "--", path.name)
    regression(repo)
    target_check(repo, case)
    return git(repo, "rev-parse", "main")


def replay(repo, checks):
    """Run the same tests outside the factory from the exact commits, including failed attempts."""
    outputs = {}
    for status, sha in checks:
        with tempfile.TemporaryDirectory() as tmp:
            for name in ("service.py", "test_service.py", "test_pending.py"):
                blob = subprocess.check_output(["git", "show", f"{sha}:{name}"], cwd=repo, env=clean_env(), timeout=15)
                (Path(tmp) / name).write_bytes(blob)
            run = subprocess.run([sys.executable, "-B", "-m", "unittest", "-v"], cwd=tmp, env=clean_env(),
                                 text=True, capture_output=True, timeout=15)
            require("Ran 2 tests" in run.stderr and "test_pending_before_expiry" in run.stderr, run.stderr)
            if status == "FAIL":
                require(run.returncode == 1 and "TypeError: read-only snapshot" in run.stderr, run.stderr)
            else:
                require(run.returncode == 0 and run.stderr.strip().endswith("OK"), run.stderr)
            outputs[sha] = run.stderr
    return outputs


def run(base, case, evidence):
    root = base.parent / case
    repo = shutil.copytree(base, root / "repo")
    factory = Factory(root, evidence / (case + ".log"))
    factory.use_adapter("integration_agent.py")
    initial = git(repo, "rev-parse", "main")
    red = case == "red"
    if red:
        target = advance(repo, case)
    with factory.server():
        card = start_card(factory, repo, FEATURE)
        if not red:
            wait_for(factory, card, "merge", live=True, marker=root / "waiting")
            original, approved = (root / "repair.review").read_text().split()
            require(approved == initial == git(repo, "rev-parse", "main"), "Unexpected first approval")
            target = advance(repo, case)
            (root / "advanced").touch()
        job = wait_for(factory, card, "merged")

    route = [(e["stepId"], e["outcome"]) for e in job["events"] if e.get("outcome")]
    paths = factory.home.glob("**/visit-*/*.receipt.json")
    receipts = [json.loads(p.read_text()) for p in sorted(paths, key=lambda p: int(p.parent.name.removeprefix("visit-")))]
    (evidence / (case + "-visits.json")).write_text(json.dumps(dict(route=route, receipts=receipts), indent=2))
    source, approved = (root / ("repair.review" if red else "revised.review")).read_text().split()
    require(approved == target, "Stale target approval")
    head = git(repo, "rev-parse", "main")
    events = (root / "repair.pr").read_text().splitlines()
    integrations = []
    if red:
        expected = PREFIX + [("gate", "FAIL"), ("build", "completed"), ("gate", "PASS")]
        history = [f"open {source} main"]
        failed = git(repo, "rev-parse", source + "^")
        checks = [("FAIL", failed), ("PASS", source)]
    else:
        expected = PREFIX + [("gate", "PASS")] + REVIEW
        history = [f"open {original} main", f"comment {original} {initial}", f"update {source} main"]
        checks = [("PASS", original)]
        if case == "conflict":
            expected += [("merge", "CONFLICT"), ("resolve", "RESOLVED")]
            integrated = source
        else:
            expected += [("merge", "REVIEW_REQUIRED"), ("approve", "UPDATE_REQUIRED"),
                         ("refresh", "RECHECK"), ("recheck", "FAIL")]
            integrated = git(repo, "rev-parse", source + "^")
            require(git(repo, "merge-tree", "--write-tree", original, target) ==
                    git(repo, "rev-parse", integrated + "^{tree}"), "Combined tree differs from clean preview")
            checks.append(("FAIL", integrated))
        expected += [("rebuild", "completed"), ("recheck", "PASS")]
        checks.append(("PASS", source))
        integrations.append(integrated)
        require(git(repo, "show", "-s", "--format=%P", integrated).split() == [original, target], integrated)
    require(route == expected + REVIEW + [("merge", "MERGED")], route)
    require(events == history + [f"comment {source} {target}", "merge", f"merged {head}"], events)
    require(all(s["status"] == "done" for s in job["steps"]), "Unexpected retry")
    verify_reports(receipts, checks)
    delivery, = [r for r in receipts if r["Id"] == "merge" and r["Outcome"] == "MERGED"]
    result = verify_checkout(factory, job, FEATURE, source, target, events, delivery, integrations)
    require(git(repo, "diff", "--name-status", target, head).splitlines() ==
            ["M\tservice.py", "A\ttest_pending.py"], "Unexpected change on main")
    require(not git(repo, "diff", checks[0][1], head, "--", "test_pending.py"), "Test changed during rework")
    outputs = replay(repo, checks)
    target_check(repo, case, delivered=True)
    observed = check_cli(repo)
    print(case, initial, target, source, head, checks, flush=True)
    (evidence / (case + ".json")).write_text(json.dumps(dict(result, initial=initial, route=route,
        checks=checks, replay=outputs, observed=observed), indent=2))
    return job["boardVersions"]


def verify_reports(receipts, checks):
    reports = [r for r in receipts if r["Id"] == "checks"]
    require([(r["Outcome"], r["Text"].splitlines()[0]) for r in reports] ==
            [(status, "Verified commit: " + sha) for status, sha in checks], reports)
    for r in reports:
        require(("TypeError: read-only snapshot" in r["Text"]) if r["Outcome"] == "FAIL"
                else r["Text"].strip().endswith("OK"), r)
    for member in ("acceptance", "general", "health"):
        reviews = [r["Text"].splitlines()[0] for r in receipts if r["Id"] == member]
        require(reviews == ["Verified commit: " + sha for status, sha in checks if status == "PASS"], reviews)


def main():
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="integration-", dir=parent))
    print(evidence, flush=True)
    with tempfile.TemporaryDirectory(prefix="kugg-integration-") as tmp:
        base = dispatcher(tmp, broken=False)
        versions = control(base, "feature", evidence)
        for case in ("red", "advance", "conflict"):
            require(run(base, case, evidence) == versions, "Board versions differ")


if __name__ == "__main__":
    main()
