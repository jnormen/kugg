"""Local test double for the two North Depot members."""
import json
from pathlib import Path
import shutil
import time

from factory import require, run_agent


def process(role, visit, root):
    require(not shutil.which("git"), "Unexpected Git on the agent's PATH")
    workspace = Path.cwd()
    require(workspace == visit.parent / "workspace", workspace)
    prompt = (visit / (role + ".prompt.txt")).read_text()
    order = (visit.parent / "feature.md").read_text()
    entries = json.loads(order.splitlines()[-1])
    case = (root / "case").read_text()
    bins = workspace / "bins.json"
    if role == "sorter":
        totals = {}
        for shelf, count in entries:
            totals[shelf] = totals.get(shelf, 0) + count
        if case in ("blind", "recount") and not bins.exists():
            totals["A"], totals["B"] = totals["B"], totals["A"]
        bins.write_text(json.dumps(totals, sort_keys=True))
        return "COUNTED", bins.read_text()

    require(role == "clerk", role)
    review = root / "review"
    if review.is_dir() and visit.name == "visit-2":
        # Only the first reconciliation is under test. The driver owns the CLI and its launch limit.
        (review / "ready").touch()
        deadline = time.monotonic() + 180
        while not (review / "answer.json").exists():
            require(time.monotonic() < deadline, "Missing decision")
            time.sleep(.1)
        answer = json.loads((review / "answer.json").read_text())
        if answer["label"]:
            (workspace / "label.txt").write_text(answer["label"].rstrip("\n") + "\n")
        return answer["outcome"], answer["report"]

    counts = json.loads(bins.read_text())
    require(sum(counts.values()) == sum(qty for _, qty in entries), counts)
    if case != "blind":
        expected = {key: sum(qty for shelf, qty in entries if shelf == key) for key, _ in entries}
        if counts != expected:
            return "RECOUNT", "Bin mismatch in " + bins.read_text()

    header, = [line for line in prompt.splitlines() if line.startswith("Heading ")]
    label = workspace / "label.txt"
    first_line = header.removeprefix("Heading ") + "\n"
    if case == "restart":
        if not label.exists():
            label.write_text(first_line)
            (root / "printing").touch()
            time.sleep(60)
            raise TimeoutError("Expected the owner to stop the clerk")
        require(label.read_text() == first_line, "Changed draft or skill")
    else:
        with label.open("x") as output:
            output.write(first_line)
    with label.open("a") as output:
        for key in sorted(counts):
            output.write(f"{key}={counts[key]}\n")
    return "BALANCED", "Ten items filed."


if __name__ == "__main__":
    run_agent(process)
