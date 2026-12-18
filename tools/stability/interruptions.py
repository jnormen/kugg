"""Drive real owner actions at the two edges of the runner lease."""
from concurrent.futures import ThreadPoolExecutor, wait
from contextlib import contextmanager
import os
from pathlib import Path
import tempfile
import time

from factory import Factory, repository, require, git


def observed(factory, key, predicate):
    deadline = time.monotonic() + 40
    while True:
        entries = [e for b in factory.boards() for e in b["jobs"] if e["job"]["id"] == key]
        require(len(entries) == 1, ("missing card", key))
        entry = entries[0]
        if predicate(entry):
            return entry["job"]
        require(time.monotonic() < deadline, ("unexpected state", key, entry["job"]["stage"], entry["actions"]))
        time.sleep(.1)


@contextmanager
def hold_lock(path):
    # FileShare.None uses flock on Unix. On Windows an open read handle already
    # excludes a new handle requesting no sharing.
    with path.open("rb") as handle:
        if os.name != "nt":
            import fcntl
            fcntl.flock(handle, fcntl.LOCK_EX)
        yield


def during_handoff(f, job, clients=1, **options):
    # Recreate the window after owner=null is durable but before runner.lock is released.
    path, = [p for p in f.home.rglob("runner.lock") if p.parent.name == job["id"]]
    with ThreadPoolExecutor(max_workers=clients) as pool:
        with hold_lock(path):
            requests = [pool.submit(f.answer, job, "", **options) for _ in range(clients)]
            early = wait(requests, timeout=.5).done
            require(not early, ("action did not wait for lease", options, [r.result() for r in early]))
        replies = [r.result(timeout=10) for r in requests]
        require(sorted(r[0] for r in replies) == [202] + [409] * (clients - 1), replies)


def cancel_handoff(f, question):
    during_handoff(f, question, cancel=True)
    final = observed(f, question["id"], lambda e: not e["live"] and e["job"].get("ended"))
    require(final["decision"] == "cancelled" and final["stage"] == "rejected", final["stage"])
    require(f.answer(question, "Too late")[0] == 409, "accepted an answer after cancellation")


def exercise_interruption(log, record):
    with tempfile.TemporaryDirectory(prefix="kugg-stop-") as directory:
        root = Path(directory).resolve()
        repo = repository(root, "checkout")
        head = git(repo, "rev-parse", "HEAD")
        f = Factory(root, log)
        tools = root / "bin"
        # Pause the dispatcher after intake so a live owner can stop it.
        f.use_adapter()
        (tools / "hold").touch()
        with f.server():
            key = f.start((0, f.attach(repo)))
            running = observed(f, key, lambda e: e["live"] and (tools / "working").exists())
            require(f.answer(running, "", stop=True)[0] == 202, "stop refused")
            stopped = observed(f, key, lambda e: not e["live"] and any(a["id"] == "resume" for a in e["actions"]))
            require(stopped["stage"] == "triage", stopped["stage"])
            record("interrupted", card=key, stage=stopped["stage"])
        f = Factory(root, log)
        with f.server():
            during_handoff(f, stopped, interruptedAt=stopped["updated"])
            question = observed(f, key, lambda e: not e["live"] and e["job"]["stage"] == "needs-human")
            require(question["workflow"]["pausedAt"] == "triage", question["workflow"])
            require(sum(s["step"] == "intake" for s in question["steps"]) == 1, "intake executed twice")
            require(f.answer(stopped, "", interruptedAt=stopped["updated"])[0] == 409, "stale resume")
            record("resumed", card=key, stage=question["stage"])
            during_handoff(f, question, clients=2, consult="architect")
            advised = observed(f, key, lambda e: not e["live"] and any(
                item["path"].endswith("-architect.md") for item in e["files"]))
            require(advised["stage"] == "needs-human" and advised["workflow"]["visit"] ==
                    question["workflow"]["visit"], "advice advanced the visit")
            require(sum(s["step"] == "consult-architect" for s in advised["steps"]) == 1, "duplicate advice")
            record("advice", card=key, accepted=1, rejected=1)
            cancel_handoff(f, question)
            record("cancelled", card=key)
        require(git(repo, "rev-parse", "HEAD") == head and not git(repo, "status", "--porcelain"), "changed target")
