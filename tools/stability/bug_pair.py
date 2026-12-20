"""One Enterprise bug, two candidate fixes. Local server, runner and Git with scripted agents."""
import json
from pathlib import Path
import shutil
import tempfile
import time

from bug_agent import REQUEST, RULE, probe, regression
from factory import ENTRY, ROOT, Factory, board_of, git, require


def wait_for(factory, card, stage, *, live=False, marker=None):
    deadline = time.monotonic() + 90
    while time.monotonic() < deadline:
        entries = [e for b in factory.boards() for e in b["jobs"]]
        require(len(entries) <= 1, "Duplicate card")
        if entries:
            job = entries[0]["job"]
            require(job["id"].removesuffix("~orchestrator") == card, job["id"])
            if job["stage"] == stage:
                if entries[0]["live"] == live and (marker is None or marker.exists()):
                    return job
            else:
                require(job["stage"] not in ("failed", "rejected", "stopped", "needs-human", "merged"),
                        (stage, job["stage"], job.get("note"), job["steps"][-1:]))
        time.sleep(.2)
    raise TimeoutError(f"{card} did not reach {stage} (live={live})")


def resume(factory, job):
    require(factory.answer(job, "", interruptedAt=job["updated"])[0] == 202, "Resume refused")
    require(factory.answer(job, "", interruptedAt=job["updated"])[0] == 409, "Duplicate resume accepted")


def interrupt_delivery(factory, card, repo, evidence):
    root = factory.root
    before = wait_for(factory, card, "merge", live=True, marker=root / "delivered")
    source, target = (root / "repair.review").read_text().split()
    head = git(repo, "rev-parse", "main")
    require(git(repo, "show", "-s", "--format=%P", head).split() == [target, source], head)
    require(not before.get("ended") and not before.get("mergeCommit") and
            not list(factory.home.rglob("merge.receipt.json")), "Delivery already acknowledged")
    (evidence / "before-restart.json").write_text(json.dumps(dict(card=card, stage=before["stage"],
        visit=before["workflow"]["visit"], merged=head, source=source, base=target, receipt=False), indent=2))
    factory.proc.kill()
    factory.proc.wait(10)
    (root / "server-down").touch()
    deadline = time.monotonic() + 10
    while not (root / "abandoned").exists():
        require(time.monotonic() < deadline, "Old agent did not abandon its report")
        time.sleep(.05)
    return before, head


def start_card(factory, repo, request):
    factory.attach(repo)
    return factory.request("workspace/run", dict(workspace=ENTRY, request=request, repository=str(repo),
                                                  tool="codex", auto=True), (202,))[1]


def execute(factory, repo, case, evidence, request=REQUEST):
    base = git(repo, "rev-parse", "main")
    with factory.server():
        card = start_card(factory, repo, request)
        if case == "interrupted":
            failed = wait_for(factory, card, "failed")
            require(failed["failedAt"] == "fix" and (factory.root / "draft.py").exists(), failed.get("note"))
            require(git(repo, "rev-parse", failed["branch"], "main").splitlines() == [base, base], "Early commit")
            resume(factory, failed)
        if case != "restart":
            return wait_for(factory, card, "merged")
        before, delivered = interrupt_delivery(factory, card, repo, evidence)
    with factory.server():
        # The restored grant is still valid. Stop it explicitly before resuming.
        restored = wait_for(factory, card, "merge", live=True)
        require(restored["workflow"]["visit"] == before["workflow"]["visit"] and
                restored["assignment"]["id"] == before["assignment"]["id"] and
                restored["assignment"]["leaseId"] == before["assignment"]["leaseId"], "Assignment changed")
        require(factory.answer(restored, "", stop=True)[0] == 202, "Stop refused")
        resume(factory, wait_for(factory, card, "merge"))
        job = wait_for(factory, card, "merged")
        require(git(repo, "rev-parse", "main") == delivered, "Target moved on retry")
        return job


def run(base, case, evidence):
    root = base.parent / case
    repo = shutil.copytree(base, root / "repo")
    factory = Factory(root, evidence / (case + ".log"))
    factory.use_adapter("bug_agent.py")
    job = execute(factory, repo, case, evidence)
    return verify_run(base, factory, job, evidence)


def verify_run(base, factory, job, evidence, success="PASS"):
    case = factory.root.name
    repo = factory.root / "repo"
    steps = job["steps"]
    results = [s["outcome"] for s in steps if s["step"] == "verifier"]
    required = ["CHANGES", "PASS"] if case == "expiry" else [success]
    require(results == required and job["type"] == "bug" and board_of(job) == "dark-factory", results)
    unfinished = [(s["step"], s["status"]) for s in steps if s["status"] != "done"]
    require(unfinished == {"interrupted": [("fixer", "error")], "restart": [("merge", "stopped")]}.get(case, []), unfinished)
    sequence = [s["step"] for s in steps if s["status"] == "done" and
                s["step"] in ("fixer", "checks", "verifier", "pr-create", "approver", "merge")]
    require(sequence == ["fixer", "checks", "verifier"] * len(required) + ["pr-create", "approver", "merge"], sequence)
    result = verify_delivery(base, factory, job, REQUEST)
    receipts = [json.loads(p.read_text()) for p in factory.home.rglob("verifier.receipt.json")]
    require(len(receipts) == len(required), receipts)
    passed = [r for r in receipts if r["Outcome"] == required[-1]]
    require(len(passed) == 1 and "Verified commit: " + result["source"] in passed[0]["Text"].splitlines(), receipts)
    require([s["outcome"] for s in steps if s["step"] == "checks"] == ["PASS"] * len(required), sequence)
    require(any(s["step"] == "health" and s["outcome"] == "PASS" for s in steps), "Missing review")
    counts = probe(repo)
    require(counts == [0, 4, 0], "Merged result failed independent probe")
    tests = regression(repo)
    if case == "expiry":
        # Would the tests actually delivered to main catch the rejected repair again?
        rejected = git(repo, "rev-parse", result["source"] + "^")
        changes, = [r for r in receipts if r["Outcome"] == "CHANGES"]
        require("Verified commit: " + rejected in changes["Text"].splitlines(), changes)
        require("test_batch_at_expiry) ... ok" in tests, tests)
        with tempfile.TemporaryDirectory() as directory:
            replay = Path(directory)
            (replay / "service.py").write_text(git(repo, "show", rejected + ":service.py") + "\n")
            shutil.copyfile(repo / "test_service.py", replay / "test_service.py")
            require(probe(replay) == [0, 0, 0], "Wrong rejected revision")
            result["regressionOnRejected"] = regression(replay, expired=True)
    print(case, results, result["base"], result["source"], result["merged"])
    (evidence / (case + ".json")).write_text(json.dumps(dict(result, counts=counts, receipts=receipts), indent=2))
    return job["boardVersions"]


def verify_delivery(base, factory, job, request):
    root = factory.root
    repo = root / "repo"
    source, target = (root / "repair.review").read_text().split()
    head = git(repo, "rev-parse", "main")
    events = (root / "repair.pr").read_text().splitlines()
    require(events == [f"open {source} main", f"comment {source} {target}", "merge", f"merged {head}"], events)
    delivery, = [json.loads(p.read_text()) for p in factory.home.rglob("merge.receipt.json")]
    require(target == git(base, "rev-parse", "main"), target)
    return verify_checkout(factory, job, request, source, target, events, delivery)


def verify_checkout(factory, job, request, source, target, events, delivery, integrations=()):
    repo = factory.root / "repo"
    head = git(repo, "rev-parse", "main")
    require(delivery["Id"] == "merge" and delivery["Outcome"] == "MERGED" and head in delivery["Text"], delivery)
    require(job.get("ended") and job["successful"] and not job.get("cleanupPending") and
            not job.get("assignment") and not job.get("running"), job["stage"])
    require(not Path(job["worktree"]).exists(), "Card worktree left behind")
    merges = git(repo, "rev-list", "--merges", target + "..main").splitlines()
    require(merges == [head, *integrations], merges)
    branches = git(repo, "branch", "--format=%(refname:short)").splitlines()
    trees = git(repo, "worktree", "list", "--porcelain").splitlines()
    require(branches == ["main"] and [t for t in trees if t.startswith("worktree ")] == ["worktree " + repo.as_posix()],
            (branches, trees))
    require(job["mergeCommit"] == head, job["id"])
    require(git(repo, "show", "-s", "--format=%P", head).split() == [target, source], head)
    require(not git(repo, "status", "--porcelain") and git(repo, "rev-parse", "HEAD") == head, "Dirty target")
    require(git(repo, "rev-parse", "main^{tree}") == git(repo, "rev-parse", source + "^{tree}"), "Merge changed content")
    return dict(base=target, source=source, merged=head, request=request, stage=job["stage"], ended=job["ended"],
                merges=merges, branches=branches, worktrees=trees, simulatedPr=events, delivery=delivery,
                versions=job["boardVersions"], card=job["id"], steps=job["steps"])


def dispatcher(tmp, *, broken):
    base = shutil.copytree(ROOT / "tools/Kugg.Evaluation/fixture", Path(tmp).resolve() / "base")
    if broken:
        code = base / "service.py"
        code.write_text(code.read_text().replace(RULE, "False"))
    else:
        (base / "README.md").write_bytes(b"# Dispatcher\n\nView the batch.\n\n`python3 -B service.py probe demo 2 59`\n")
    git(base, "init", "-q", "-b", "main")
    git(base, "config", "user.name", "Kugg stability")
    git(base, "config", "user.email", "stability@example.invalid")
    git(base, "add", "service.py", "test_service.py")
    if not broken:
        git(base, "add", "README.md")
    git(base, "commit", "-qm", "Dispatcher checkpoint")
    regression(base, broken=broken)
    return base


def main():
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="bug-pair-", dir=parent))
    print(evidence, flush=True)
    with tempfile.TemporaryDirectory(prefix="kugg-repair-") as tmp:
        base = dispatcher(tmp, broken=True)
        versions = run(base, "healthy", evidence)
        for case in ("expiry", "interrupted", "restart"):
            require(run(base, case, evidence) == versions, "Board versions differ between cases")


if __name__ == "__main__":
    main()
