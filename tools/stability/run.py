"""Explicit manual campaign. No registration with a build, scheduler or test runner."""
import argparse
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import random
import subprocess
import sys
import tempfile
import time
import traceback

from factory import ROOT, delivery, exercise
from interruptions import exercise_interruption


def run():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--rounds", type=int, default=3, help="Independent factories, 1..100")
    parser.add_argument("--cards", type=int, default=12, help="Concurrent UX cards per round, 3..24")
    parser.add_argument("--seed", type=int, default=20261218, help="Shuffle repository assignments")
    parser.add_argument("--live", action="store_true", help="One extra read-only Codex invocation after all rounds")
    options = parser.parse_args()
    if not 1 <= options.rounds <= 100 or not 3 <= options.cards <= 24:
        parser.error("Use 1..100 rounds and 3..24 cards")
    if any(os.getenv(key, "").lower() not in ("", "false", "0") for key in ("CI", "GITHUB_ACTIONS", "TF_BUILD")):
        parser.error("Manual local use only")

    base = ROOT / "artifacts/stability"
    base.mkdir(exist_ok=True, parents=True)
    out = Path(tempfile.mkdtemp(prefix=datetime.now(timezone.utc).strftime("%Y%m%d-%H%M%SZ-"), dir=base))
    print(out, flush=True)
    start = time.monotonic()

    def record(event, **details):
        entry = dict(event=event, elapsed=round(time.monotonic() - start, 3), **details)
        with (out / "events.jsonl").open("a", encoding="utf-8") as stream:
            print(json.dumps(entry), file=stream)
        print(entry, flush=True)

    record("start", **vars(options))
    try:
        # Always build the current source, never silently test yesterday's assemblies.
        with (out / "build.log").open("w") as log:
            subprocess.run(["dotnet", "build", "Kugg.slnx", "-c", "Release"], cwd=ROOT, timeout=300,
                           stdout=log, stderr=subprocess.STDOUT, check=True)
        for index in range(options.rounds):
            seed = options.seed + index
            folder = out / str(seed)
            folder.mkdir()
            record("round", seed=seed)
            exercise(folder / "pressure.log", options.cards, random.Random(seed), record)
            exercise_interruption(folder / "interrupt.log", record)
            menu = delivery(folder / "delivery.log", record)
            (folder / "routes.txt").write_text(menu, encoding="utf-8")
            record("round-passed", seed=seed)
        if options.live:
            from decisions import live
            live(menu, record)
        record("passed", rounds=options.rounds, cards=options.rounds * (options.cards + 5),
               live="passed" if options.live else "not run")
        return 0
    except (Exception, KeyboardInterrupt) as exc:
        record("failed", reason=str(exc))
        traceback.print_exc()
        (out / "error.log").write_text(traceback.format_exc(), encoding="utf-8")
        return 1


if __name__ == "__main__":
    sys.exit(run())
