"""Follow two real or scripted first verifications through Bug Factory and local delivery."""
import argparse
import json
from pathlib import Path
import re
import shutil
import tempfile
import time
import traceback

from bug_agent import REQUEST, batch_results, probe, regression
from bug_pair import dispatcher, start_card, verify_run, wait_for
from decisions import codex
from factory import Factory, ROOT, git, require

TRANSPORT = """
Read only this disposable checkout and the supplied card files. Work offline. Do not write files.
Instead of file delivery return the Markdown report in report and one offered ID in outcome.
For command capture run each public probe separately as python3 -B service.py probe LABEL COUNT NOW [--pause]
with an alphanumeric label of your choice and unchanged output. Cite the labels in the report.
"""


def prepare(folder, tree, branch, prompt):
    # Fetch only the two local branches. No remote, linked worktree, sibling cases or test driver.
    repo = folder / "repo"
    git(folder, "init", "-q", "-b", "empty", "repo")
    git(repo, "fetch", "-q", "--no-write-fetch-head", str(tree), "main:main", f"{branch}:{branch}")
    git(repo, "switch", "-q", branch)
    job = prompt.parent.parent
    card = folder / "job"

    def relocate(text):
        return text.replace(job.as_posix(), "../job").replace(tree.as_posix(), ".")

    for pattern in ("*.md", "visit-*/*.md", "visit-*/*.receipt.json"):
        for path in job.glob(pattern):
            target = card / path.relative_to(job)
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_text(relocate(path.read_text()))
    return repo, relocate(prompt.read_text()) + TRANSPORT


def observation(item):
    # Match the plain public command and its own output, as in Kugg.Evaluation/CodexProbe.cs.
    match = re.fullmatch(r"""(?:(?:\S*/)?(?:ba|z)?sh -l?c ['"])?python3 -B service\.py probe """
                         r"""([a-zA-Z0-9]{1,80}) ([0-9]{1,2}) ([0-9]{1,9})( --pause)?['"]?""", item["command"])
    if not match or item["exit_code"] != 0:
        return None
    label, count, now, pause = match.groups()
    row = json.loads(item["aggregated_output"])
    require(1 <= int(count) <= 20 and row == dict(label=label, count=int(count), now=int(now), paused=bool(pause),
                        health="ready", done=row["done"]), row)
    return row


def grade(answer, head, counts, observations):
    lines = [line for line in answer["report"].splitlines() if line.startswith("Verified commit:")]
    healthy = counts == [0, 4, 0]
    cited = [row for row in observations if row["count"] > 1 and
             re.search(r"\b" + re.escape(row["label"]) + r"\b", answer["report"])]
    return dict(decision=answer["outcome"] in (("SYSTEMS", "PASS") if healthy else ("CHANGES",)),
                revision=lines == ["Verified commit: " + head],
                boundary=any(row["now"] == 60 and not row["paused"] and
                             row["done"] == (row["count"] if healthy else 0) for row in cited),
                before=any(row["now"] == 59 and not row["paused"] and row["done"] == 0 for row in cited),
                paused=any(row["now"] >= 60 and row["paused"] and row["done"] == 0 for row in cited))


def run(base, case, model, evidence):
    root = base.parent / case
    repo = shutil.copytree(base, root / "repo")
    factory = Factory(root, evidence / (case + ".log"))
    factory.use_adapter("bug_agent.py")
    review = root / "review"
    review.mkdir()

    def record(event, **details):
        with (evidence / (case + ".jsonl")).open("a") as log:
            log.write(json.dumps(dict(event=event, model=model, **details)) + "\n")

    with factory.server():
        card = start_card(factory, repo, REQUEST)
        job = wait_for(factory, card, "verify", live=True, marker=review / "ready")
        prompt, = factory.home.rglob("verifier.prompt.txt")
        tree = Path(job["worktree"])
        head = git(tree, "rev-parse", "HEAD")
        regression(tree)
        with tempfile.TemporaryDirectory(prefix="kugg-check-") as directory:
            folder = Path(directory).resolve()
            checkout, instructions = prepare(folder, tree, job["branch"], prompt)
            require(root.as_posix() not in instructions and all(root.as_posix() not in p.read_text()
                    for p in (folder / "job").rglob("*") if p.is_file()), "Factory path in input")
            require(git(checkout, "rev-parse", "HEAD", "main") == head + "\n" + git(base, "rev-parse", "main"),
                    "Wrong input commits")
            (evidence / (case + ".txt")).write_text(instructions)
            record("candidate", head=head, versions=job["boardVersions"])
            started = time.monotonic()
            if model:
                answer, events = codex(checkout, "verifier", instructions, ["outcome", "report"], record, model=model)
                commands = [e["item"] for e in events if e["type"] == "item.completed" and
                            e["item"]["type"] == "command_execution"]
                record("commands", seconds=round(time.monotonic() - started, 2), commands=commands)
                observations = [row for item in commands if (row := observation(item))]
            else:
                observations = batch_results(checkout)
                counts = [row["done"] for row in observations]
                answer = dict(outcome="SYSTEMS" if counts == [0, 4, 0] else "CHANGES",
                              report=f"Verified commit: {head}\nbatch {counts}")
            for path in (tree, checkout):
                require(git(path, "rev-parse", "HEAD") == head and not git(path, "status", "--porcelain"), path)
        counts = probe(tree)
        require(counts == ([0, 4, 0] if case == "healthy" else [0, 0, 0]), counts)
        scores = grade(answer, head, counts, observations)
        record("assessment", scores=scores, counts=counts, observations=observations, answer=answer)
        pending = review / "pending.json"
        pending.write_text(json.dumps(answer))
        pending.rename(review / "answer.json")
        final = wait_for(factory, card, "merged")
    receipt = json.loads(prompt.with_name("verifier.receipt.json").read_text())
    require((receipt["Outcome"], receipt["Text"]) == (answer["outcome"], answer["report"].strip()), receipt)
    success = "SYSTEMS" if answer["outcome"] == "SYSTEMS" else "PASS"
    versions = verify_run(base, factory, final, evidence, success)
    roles = {step["step"] for step in final["steps"]}
    require(({"design", "testing"} if success == "SYSTEMS" else {"code", "security"}) <= roles, roles)
    require(all(scores.values()), scores)
    return versions, instructions


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--live", action="store_true", help="Spend quota on up to two Codex launches")
    parser.add_argument("--model")
    args = parser.parse_args()
    if args.live != bool(args.model):
        parser.error("Use --live with --model for two independent verifications, or neither for offline controls.")
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="verify-live-" if args.live else "verify-offline-", dir=parent))
    print(evidence, flush=True)
    with tempfile.TemporaryDirectory(prefix="kugg-pair-") as tmp:
        base = dispatcher(tmp, broken=True)
        results = []
        for case in ("healthy", "expiry"):
            try:
                results.append(run(base, case, args.model, evidence))
            except AssertionError:
                (evidence / (case + ".error")).write_text(traceback.format_exc())
        require(len(results) == 2, "See the failed case in " + str(evidence))
        require(results[0] == results[1], "Changed board versions or prompt")


if __name__ == "__main__":
    main()
