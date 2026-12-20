"""P0 control with workspace skills, no repository and no Git on the runner's PATH."""
import hashlib
import json
import os
from pathlib import Path
import shutil
import tempfile

from factory import Factory, ROOT, require
from interruptions import observed

SPACE = "north-depot"
BOARD = SPACE + "/shelves"
ORDER = 'Count the arrivals by bin and print the stock label.\n[["B",4],["A",2],["A",4]]'
SKILLS = {
    "inventory": "Group the arrival pairs by bin and sum units including repeated bins. Write bins.json.",
    "reconcile": "Compare bins.json with each bin in the order. Report discrepancies or finish label.txt.\nHeading STOCK",
}


def skill_bytes(name, heading):
    task = SKILLS[name].replace("STOCK", heading)
    return f"---\nname: {name}\ndescription: Count stock by bin.\naccess: write\n---\n{task}\n".encode()


def install(factory):
    tools = factory.root / "bin"
    factory.use_adapter("depot_agent.py")
    if os.name != "nt":
        (tools / "dirname").symlink_to(shutil.which("dirname"))
    path = os.pathsep.join([str(tools), str(Path(shutil.which("dotnet")).resolve().parent)])
    require(not shutil.which("git", path=path), "Expected a PATH without Git")
    factory.env["PATH"] = path
    workspace = factory.home / "workspaces" / SPACE
    workspace.mkdir(parents=True)
    shutil.copyfile(Path(__file__).with_name("depot.yaml"), workspace / "workspace.yaml")
    for name in SKILLS:
        skill = workspace / "skills" / name / "SKILL.md"
        skill.parent.mkdir(parents=True)
        skill.write_bytes(skill_bytes(name, "STOCK"))
    return workspace / "skills" / "reconcile" / "SKILL.md"


def start(factory, case):
    (factory.root / "case").write_text(case)
    return factory.request("workspace/run", dict(workspace=BOARD, request=ORDER, tool="codex", auto=True), (202,))[1]


def verify_assignments(job, folder, heading, evidence, case):
    for step in job["steps"]:
        name = "inventory" if step["step"] == "sorter" else "reconcile"
        require(step["agent"] == name and step["skills"] == [name], step["agent"])
        included, = step["promptUsage"]["included"]
        version = hashlib.sha256(skill_bytes(name, heading)).hexdigest()[:16].upper()
        require(included["id"] == name and included["version"] == version, included)
        visit = step["workspaceRun"]["visit"]
        prompt = folder.parent / f"visit-{visit}" / (step["step"] + ".prompt.txt")
        if step["status"] == "stopped":
            # Resume reuses the visit number and prompt path.
            prompt = evidence / "before-stop.prompt.txt"
        text = prompt.read_text()
        require(SKILLS[name].replace("STOCK", heading) in text and "This step does not use a Git repository" in text, prompt)
        if name == "reconcile":
            require("Print bins alphabetically" in text and "Repository inputs [||]" in text, prompt)
        if step["status"] == "done":
            shutil.copyfile(prompt, evidence / f"{case}-{visit}-{prompt.name}")


def verify(factory, card, case, evidence):
    job = observed(factory, card, lambda e: not e["live"] and (e["job"].get("ended") or e["job"]["stage"] == "failed"))
    require(job["stage"] == "done" and job["successful"] and not job.get("cleanupPending"), job.get("note"))
    require(not any(job.get(k) for k in ("repo", "branch", "base", "mergeCommit", "pullRequest", "assignment")), job["id"])
    folder = Path(job["worktree"])
    require(folder.name == "workspace" and folder.parent.name == card and factory.home in folder.parents, folder)
    counts = json.loads((folder / "bins.json").read_text())
    label = (folder / "label.txt").read_text()
    heading = "UNITS" if case == "new" else "STOCK"
    correct = counts == {"A": 6, "B": 4} and label == f"{heading}\nA=6\nB=4\n"
    require(correct == (case != "blind"), (case, counts, label))
    if case == "blind":
        require(counts == {"A": 4, "B": 6} and label == "STOCK\nA=4\nB=6\n", label)
    if case in ("blind", "recount"):
        first = folder.parent / "visit-1/sorter.md"
        require(json.loads(first.read_text()) == {"A": 4, "B": 6}, "Missing swapped bins")
    outcomes = [(s["step"], s["status"], s.get("outcome")) for s in job["steps"]]
    tally = ("sorter", "done", "COUNTED")
    expected = [tally]
    if case == "recount":
        expected.extend([("clerk", "done", "RECOUNT"), tally])
    if case == "restart":
        expected.append(("clerk", "stopped", None))
    require(outcomes == expected + [("clerk", "done", "BALANCED")], outcomes)
    verify_assignments(job, folder, heading, evidence, case)
    version = job["boardVersions"]["shelves"]
    print(case, card, version, outcomes, "correct" if correct else "wrong bins detected", flush=True)
    (evidence / (case + ".json")).write_text(json.dumps(dict(job=job, order=ORDER, bins=counts,
        label=label, correct=correct), indent=2))
    return version


def main():
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="depot-", dir=parent))
    print(evidence, flush=True)
    with tempfile.TemporaryDirectory(prefix="kugg-depot-") as tmp:
        factory = Factory(Path(tmp).resolve(), evidence / "server.log", require_git=False)
        skill = install(factory)
        with factory.server():
            version = verify(factory, start(factory, "fresh"), "fresh", evidence)
            for case in ("blind", "recount"):
                require(verify(factory, start(factory, case), case, evidence) == version, "Different board")
            card = start(factory, "restart")
            running = observed(factory, card, lambda e: e["live"] and (factory.root / "printing").exists())
            factory.answer(running, "", space=SPACE, stop=True, allowed=(202,))
            stopped = observed(factory, card, lambda e: not e["live"] and any(a["id"] == "resume" for a in e["actions"]))
            require(stopped["stage"] == "seal", stopped["stage"])
            folder = Path(stopped["worktree"])
            require((folder / "label.txt").read_text() == "STOCK\n", "Lost draft")
            require(json.loads((folder / "bins.json").read_text()) == {"A": 6, "B": 4}, "Lost counts")
            shutil.copyfile(folder.parent / "visit-2/clerk.prompt.txt", evidence / "before-stop.prompt.txt")
            (evidence / "stopped.json").write_text(json.dumps(stopped, indent=2))
            factory.proc.kill()
            factory.proc.wait(10)
        skill.write_bytes(skill_bytes("reconcile", "UNITS"))
        with factory.server():
            for status in (202, 409):
                factory.answer(stopped, "", space=SPACE, interruptedAt=stopped["updated"], allowed=(status,))
            require(verify(factory, card, "restart", evidence) == version, "Changed board on resume")
            require(verify(factory, start(factory, "new"), "new", evidence) != version, "Live skill update ignored")
        require(not list(factory.home.rglob(".git")), "Unexpected repository")


if __name__ == "__main__":
    main()
