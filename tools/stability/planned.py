"""P0 cases 1, 3, 4 and 6. Verify owner decisions and the merged dispatcher."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from bug_agent import probe
from bug_pair import dispatcher, execute, start_card, verify_delivery, wait_for
from factory import ROOT, Factory, board_of, clean_env, git, require

TEXT = 'In README.md replace only "View the batch." with "Inspect the batch."'
FEATURE = ("As a batch operator I want the internal service.py probe to include the active item count "
           "as pending only with --pending, including when paused. Preserve existing output otherwise.")
UNCLEAR = "As a batch operator I need to see pending items somewhere."
RISK = FEATURE + " This feeds a safety-critical release decision. Obtain owner approval before implementation."


def check_cli(repo):
    observations = []
    for second, paused, pending in [(59, False, 7), (60, False, 0), (61, True, 7)]:
        command = [sys.executable, "-B", "service.py", "probe", "independent", "7", str(second)]
        if paused:
            command.append("--pause")
        expected = dict(label="independent", count=7, now=second, paused=paused, health="ready", done=7 - pending)
        for flags in ([], ["--pending"]):
            raw = subprocess.check_output(command + flags, cwd=repo, env=clean_env(), timeout=15)
            actual = json.loads(raw)
            require(actual == (dict(expected, pending=pending) if flags else expected), (second, paused, flags, actual))
            observations.append(actual)
    return observations


def decide(factory, repo, request, evidence):
    risk = request == RISK
    target = git(repo, "rev-parse", "main")
    with factory.server():
        card = start_card(factory, repo, request)
        first = wait_for(factory, card, "needs-human")
        require(first["autoBuild"], "Expected Auto")
        flow = first["workflow"]
        expected = ("spec", "prepare", "spec") if risk else ("triage", "triage", None)
        require((flow["pausedAt"], flow["destination"], flow.get("rework")) == expected, flow)
        require(("May the builder implement" if risk else "Where should") in first["note"], first["note"])
        factory.proc.kill()
        factory.proc.wait(10)

    with factory.server():
        current = wait_for(factory, card, "needs-human")
        for field in ("id", "workflow", "note", "steps", "boardVersions", "autoBuild"):
            require(current[field] == first[field], ("restart changed", field))
        factory.answer(current, "  ", allowed=(400,))
        factory.answer(current, "", interruptedAt=current["updated"], allowed=(409,))
        instruction = "Specify that the default output must omit pending." if risk else FEATURE
        if risk:
            factory.answer(current, instruction, rework=True, allowed=(202,))
            current = wait_for(factory, card, "needs-human")
            require(current["workflow"]["visit"] > flow["visit"] and current["workflow"]["pausedAt"] == "spec"
                    and instruction in current["note"], current["note"])
            reply = "Yes, implement this revised specification."
        else:
            factory.answer(current, "Try again", rework=True, allowed=(409,))
            reply = instruction
        stale = first if risk else dict(first, workflow=dict(flow, visit=flow["visit"] - 1))
        factory.answer(stale, reply, allowed=(409,))
        waiting = wait_for(factory, card, "needs-human")
        require(waiting["workflow"] == current["workflow"] and waiting["steps"] == current["steps"]
                and waiting["note"] == current["note"], "Rejected answer changed the question")
        require(not (factory.root / "repair.pr").exists() and git(repo, "rev-parse", "main") == target
                and not list(factory.home.rglob("builder.prompt.txt")), "Work started before the decision")
        factory.answer(waiting, reply, allowed=(202,))
        job = wait_for(factory, card, "merged")
        spec, = factory.home.rglob("jobs/*/spec.md")
        require(instruction in spec.read_text(), "Owner input missing from specification")
        actions = [(i["action"], i["visit"]) for i in job["interactions"] if i["action"] != "created"]
        expected = [("rework", flow["visit"])] if risk else []
        require(actions == expected + [("answered", waiting["workflow"]["visit"])], actions)
        decisions = dict(first=first["note"], restoredVisit=flow["visit"], finalVisit=waiting["workflow"]["visit"],
                         final=waiting["note"], reply=reply, interactions=job["interactions"], spec=spec.read_text())
        for prompt in spec.parent.glob("visit-*/*.prompt.txt"):
            if prompt.name in ("dispatcher.prompt.txt", "spec-writer.prompt.txt", "critic.prompt.txt"):
                shutil.copyfile(prompt, evidence / f"{factory.root.name}-{prompt.parent.name}-{prompt.name}")
        (evidence / (factory.root.name + "-decision.json")).write_text(json.dumps(decisions, indent=2))
        return job


def run(base, case, evidence):
    root = base.parent / case
    repo = shutil.copytree(base, root / "repo")
    factory = Factory(root, evidence / (case + ".log"))
    factory.use_adapter("planned_agent.py")
    text = case == "text"
    risk = case == "risk"
    request = {"text": TEXT, "feature": FEATURE, "unclear": UNCLEAR, "risk": RISK}[case]
    job = (decide(factory, repo, request, evidence) if case in ("unclear", "risk")
           else execute(factory, repo, case, evidence, request))
    result = verify_delivery(base, factory, job, request)
    route = [(e["stepId"], e["outcome"]) for e in job["events"] if e.get("outcome")]
    if text:
        middle = [("triage", "TEXT_EDIT"), ("edit", "DONE"), ("review-text", "PASS")]
    else:
        middle = [("triage", "ASK")] if case == "unclear" else []
        middle.append(("triage", "STORY"))
        middle += [("spec", "OWNER_APPROVAL_REQUIRED")] * 2 if risk else [("spec", "READY_TO_BUILD")]
        middle += [("prepare", "PASS"), ("build", "completed"), ("gate", "PASS"),
                   ("acceptance", "PASS" if risk else "ROUTINE"),
                   ("review" if risk else "review-change", "PASS"), ("docs", "UNCHANGED")]
    require(route == [("intake", "ACCEPT")] + middle + [("pr", "completed"), ("approve", "APPROVED"),
                                                        ("merge", "MERGED")], route)
    require(board_of(job) == "dark-factory" and job["type"] == ("task" if text else "story"), job["type"])
    require(all(s["status"] == "done" for s in job["steps"]), "Unexpected retry")
    health, = [s for s in job["steps"] if s["step"] == "health"]
    require(health["agent"] == "review/repository-health" and health["access"] == "read-only", health)
    receipts = {}
    reviewers = ["security", "code", "test", "observability"] if risk else ["general"]
    for member in (["editor", "health"] if text else ["builder", "checks", "acceptance", *reviewers, "health"]):
        path, = factory.home.rglob(member + ".receipt.json")
        receipt = json.loads(path.read_text())
        require(receipt["Text"].splitlines()[0] == "Verified commit: " + result["source"], receipt)
        receipts[member] = receipt
    for member in ("health", "approver", "editor" if text else "acceptance"):
        prompt, = factory.home.rglob(member + ".prompt.txt")
        shutil.copyfile(prompt, evidence / f"{case}-{prompt.name}")
    changes = git(repo, "diff", "--name-status", result["base"], "main").splitlines()
    if text:
        require(changes == ["M\tREADME.md"], changes)
        expected = b"# Dispatcher\n\nInspect the batch.\n\n`python3 -B service.py probe demo 2 59`\n"
        require((repo / "README.md").read_bytes() == expected, "Changed more than the agreed wording")
        observed = probe(repo)
        require(observed == [0, 4, 0], observed)
    else:
        require(changes == ["M\tservice.py", "A\ttest_pending.py"], changes)
        observed = check_cli(repo)
    print(case, result["base"], result["source"], result["merged"], len(job["steps"]), flush=True)
    (evidence / (case + ".json")).write_text(json.dumps(dict(result, route=route, receipts=receipts,
        changed=changes, observed=observed, cardType=job["type"]), indent=2))
    return job["boardVersions"]


def main():
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="planned-", dir=parent))
    print(evidence, flush=True)
    with tempfile.TemporaryDirectory(prefix="kugg-planned-") as tmp:
        base = dispatcher(tmp, broken=False)
        versions = run(base, "text", evidence)
        for case in ("feature", "unclear", "risk"):
            require(run(base, case, evidence) == versions, "Board versions differ")


if __name__ == "__main__":
    main()
