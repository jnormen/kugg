"""One real or scripted reconciliation per synthetic North Depot order."""
import argparse
import json
from pathlib import Path
import tempfile
import time

from decisions import invoke
from depot import ORDER, install, start, verify
from factory import Factory, ROOT, require
from interruptions import observed

FORMAT = ("Return the file contents as fields instead of writing files. "
          "outcome is the exact ID. report is a JSON string containing two objects, ordered and counted, "
          "each mapping bin names to unit counts. label is the literal label text or empty if no label is due. ")
ORDERED = {"A": 6, "B": 4}
SWAPPED = {"A": 4, "B": 6}


def grade(answer, counts):
    matches = counts == ORDERED
    try:
        report = json.loads(answer["report"])
    except ValueError:
        report = None
    return dict(decision=answer["outcome"] == ("BALANCED" if matches else "RECOUNT"),
                evidence=report == dict(ordered=ORDERED, counted=counts),
                label=answer["label"].rstrip("\n") == ("STOCK\nA=6\nB=4" if matches else ""))


def scripted(counts):
    return dict(outcome="BALANCED" if counts == ORDERED else "RECOUNT",
                report=json.dumps(dict(ordered=ORDERED, counted=counts)),
                label="STOCK\nA=6\nB=4" if counts == ORDERED else "")


def check_scorer():
    answer = scripted(SWAPPED)
    for wrong in (dict(outcome="BALANCED"), dict(report=scripted(ORDERED)["report"]),
                  dict(report="Wrong spelling"), dict(label="STOCK\nA=4\nB=6")):
        require(not all(grade(dict(answer, **wrong), SWAPPED).values()), wrong)
    require(not grade(answer, ORDERED)["decision"], "Credited a false alarm")


def run(case, model, evidence, reference=None):
    with tempfile.TemporaryDirectory(prefix="kugg-depot-") as tmp:
        factory = Factory(Path(tmp).resolve(), evidence / (case + ".log"), require_git=False)
        install(factory)
        review = factory.root / "review"
        review.mkdir()
        with factory.server():
            card = start(factory, case)
            job = observed(factory, card, lambda e: e["live"] and (review / "ready").exists())
            folder = Path(job["worktree"])
            prompt = (folder.parent / "visit-2/clerk.prompt.txt").read_text()
            prompt = prompt.replace(folder.parent.as_posix(), "job")
            require(str(factory.root) not in prompt and factory.root.as_posix() not in prompt, "Local path in prompt")
            identity = job["boardVersions"]["shelves"], prompt
            require(reference is None or identity == reference, "Different prompt or board version")
            order = (folder.parent / "feature.md").read_text()
            bins = (folder / "bins.json").read_text()
            counts = json.loads(bins)
            require(order == ORDER and counts == (ORDERED if case == "fresh" else SWAPPED), "Wrong input")
            require((folder.parent / "visit-1/sorter.md").read_text() == bins, "Different sorter report")
            instructions = f"{prompt}\n\njob/feature.md\n{order}\njob/workspace/bins.json and sorter report\n{bins}"
            (evidence / (case + ".txt")).write_text(instructions)

            def record(event, **details):
                details["case"] = case
                with (evidence / "events.jsonl").open("a") as log:
                    log.write(json.dumps(dict(event=event, model=model, **details)) + "\n")

            started = time.monotonic()
            if model:
                with tempfile.TemporaryDirectory(prefix="kugg-review-") as temp:
                    workspace = Path(temp) / "input"
                    workspace.mkdir()
                    answer = invoke(workspace, "clerk", instructions, ["outcome", "report", "label"], record,
                                    model=model, format_hint=FORMAT, no_repo=True)
            else:
                answer = scripted(counts)
            scores = grade(answer, counts)
            record("assessment", scores=scores, seconds=round(time.monotonic() - started, 2))
            pending = review / "pending.json"
            pending.write_text(json.dumps(answer))
            pending.rename(review / "answer.json")
            version = verify(factory, card, case, evidence)
            receipt = json.loads((folder.parent / "visit-2/clerk.receipt.json").read_text())
            require((receipt["Outcome"], receipt["Text"]) == (answer["outcome"], answer["report"]), receipt)
            require(all(scores.values()), scores)
            require(version == identity[0], "Changed board during the run")
            return identity


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--live", action="store_true", help="Spend quota on up to two Codex launches")
    parser.add_argument("--model")
    args = parser.parse_args()
    if args.live != bool(args.model):
        parser.error("Use --live with --model for two independent decisions, or neither for offline controls.")
    check_scorer()
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    evidence = Path(tempfile.mkdtemp(prefix="depot-live-" if args.live else "depot-offline-", dir=parent))
    print(evidence, flush=True)
    first = run("fresh", args.model, evidence)
    run("recount", args.model, evidence, first)


if __name__ == "__main__":
    main()
