"""Manual paired reviews of synthetic Git projects. No models without --live."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

sys.path.insert(0, str(Path(__file__).resolve().parent))
from decisions import BOARDS, invoke
from factory import ROOT, clean_env, git, require

SKILL = BOARDS / "Skills/review/repository-health"
SCORE = [sys.executable, "-I", "-B", str(SKILL / "score.py")]
# Each routine implements a different published rule for small whole-number inputs.
RULES = [
    ("boxes", "boxes needed at 6 items per box", "(n + 5) // 6"),
    ("labels", "two labels per item plus one for the package", "2 * n + 1"),
    ("postage", "three cents per gram with a 90 cent minimum", "max(90, 3 * n)"),
    ("tens", "the tens digit of a decimal number", "(n // 10) % 10"),
    ("mirror", "twice the distance to position 25", "2 * abs(n - 25)"),
    ("discount", "15 percent of the price rounded down to whole cents", "15 * n // 100"),
    ("capacity", "unused seats in a 30 seat room, zero for overflow", "max(0, 30 - n)"),
    ("sides", "number of edges in a cube for each cube", "n * 12"),
    ("squares", "total squares in an n by n grid, counting unit squares only", "n * n"),
    ("pairs", "unordered pairs of different objects", "n * (n - 1) // 2"),
    ("days", "whole days in the supplied hours", "n // 24"),
    ("weeks", "days beyond the last complete week", "n % 7"),
    ("refund", "full cents up to a 300 cent limit", "min(n, 300)"),
    ("triangle", "sum of the integers from one through n", "n * (n + 1) // 2"),
    ("bus", "minutes until the next departure every 15 minutes, zero at departure", "(-n) % 15"),
    ("tokens", "a reward of four per complete group of nine", "4 * (n // 9)"),
]


def fixture(repo, case, updated):
    files = {f"{name}.py": f"def {name}(n: int) -> int:\n    \"\"\"Return {rule}.\"\"\"\n    return {expr}\n"
             for name, rule, expr in RULES}
    files["fees.py"] = ("def charge(seconds):\n    \"\"\"Bill one unit per started ten seconds.\"\"\"\n"
                        + ("    return seconds // 10\n" if case == 0 else "    return (seconds + 9) // 10\n"))
    files["clock.js"] = ("// Convert a whole minute count to milliseconds.\n"
                         "export const delay = minutes => minutes * 60000;\n")
    files["alarm.js"] = ("import { delay } from './clock.js';\n"
                         "// Start the supplied millisecond timer after the selected number of minutes.\n"
                         "export const alarm = (timer, minutes) => timer(delay(minutes));\n")
    files["Stock.cs"] = ("public static class Stock {\n    // Exact fits must be accepted.\n"
                         "    public static bool Fits(int count, int limit) => count <= limit;\n}\n")
    files["test_labels.py"] = ("from labels import labels\n\ndef test_single():\n    assert labels(1) == 3\n")
    if updated:
        if case == 0:
            files["clock.js"] = ("// Convert a whole minute count to seconds.\n"
                                 "export const delay = minutes => minutes * 60;\n")
        if case == 1:
            files["Stock.cs"] = files["Stock.cs"].replace("<=", "<")
            files["test_labels.py"] = files["test_labels.py"].replace("labels(1) == 3", "labels(1) == labels(1)")
        if case == 2:
            files["boxes.py"] = files["boxes.py"].replace("(n + 5) // 6", "-(-n // 6)")
    for name, body in files.items():
        (repo / name).write_text(body, encoding="utf-8")
    git(repo, "add", ".")
    git(repo, "commit", "-qm", "snapshot")


def score(repo, cache, data, *args):
    return subprocess.check_output(SCORE + list(args), cwd=repo, input=json.dumps(data).encode(),
                                   env=dict(clean_env(), KUGG_REVIEW_CACHE=str(cache)))


def prompt(repo, files, plan):
    text = (SKILL / "checks.md").read_text(encoding="utf-8")
    source = {i: (repo / files[str(i)]).read_text(encoding="utf-8") for i in plan["read"]}
    return f"""Perform repository code health review of independent public utilities. Each public function is used
externally. Numeric inputs are nonnegative integers below 10000. Comments define the contract. No additional
requirements. All source and local measurements for this review are supplied. Check each supplied file independently. Check contracts in both directions.
Include existing debt. Try to refute each suspected risk using a concrete example. Report only confirmed harm.
{text}
For this simulation use the following compact format instead of the usual outcome and report.
Each requested numeric field corresponds to one file ID. Return a single string without markdown.
For a clean file give four pipe-separated fields. Use line number|literal short fragment on that line|concrete counterexample attempted|observed result.
For a file with a confirmed risk append five more fields: |kind|minor or severe or critical|impact|fix|verification.
Use at most one principal risk per file. Use the same rule for every file. No other pipes. No tools.
Inventory {json.dumps(files)}
Measurements {json.dumps(plan['details'], separators=(',', ':'))}
Source {json.dumps(source)}"""


def decode(answers):
    checks, findings = [], []
    for key, answer in answers.items():
        fields = [word.strip() for word in answer.split("|")]
        require(len(fields) in (4, 9), answer)
        line, anchor, challenge, note = fields[:4]
        checks.append(dict(file=int(key), line=int(line), anchor=anchor, challenge=challenge, evidence=note))
        if len(fields) == 9:
            kind, severity, impact, fix, verify = fields[4:]
            findings.append(dict(file=int(key), line=int(line), kind=kind, severity=severity,
                                 impact=impact, fix=fix, verify=verify))
    return checks, findings


def run_case(root, case, model, record):
    repo = root / "repo"
    repo.mkdir()
    git(repo, "init", "-q")
    git(repo, "config", "user.name", "Synthetic")
    git(repo, "config", "user.email", "test@example.invalid")
    fixture(repo, case, False)
    order = ["full", "history"] if case % 2 == 0 else ["history", "full"]
    for side in ["base", *order]:
        if side == order[0]:
            fixture(repo, case, True)
        cache = root / ("cold" if side == "full" else "warm")
        inventory = json.loads(score(repo, cache, {}))
        files = inventory["files"]
        prod = ",".join(i for i, name in files.items() if not name.startswith("test_"))
        tests = ",".join(i for i, name in files.items() if name.startswith("test_"))
        data = dict(commit=inventory["commit"], production=prod, tests=tests, other="", context="utilities v1")
        plan = json.loads(score(repo, cache, data, "--plan"))
        require(set(map(str, plan["read"])) == set(files), "Incomplete reading plan")
        label = f"{case}-{side}"
        body = prompt(repo, files, plan)
        record("input", case=label, plan=plan, prompt=body)
        answers = invoke(repo, label, body, [str(i) for i in plan["read"]], record, model=model,
                         format_hint="Use the compact pipe format. ")
        checks, risks = decode(answers)
        report = root / (label + ".md")
        resolutions = {i: "Reclassified, still open. " + r["impact"]
                       for i, old in plan["prior"].items() for r in risks if r["file"] == old["file"]}
        data.update(resolutions=resolutions, plan=plan["plan"], summary="Synthetic controls", checks=checks, findings=risks,
                    evidence="Independent contract checks", complexity="Direct branch inspection",
                    cohesion="Unit boundaries and calls checked")
        score(repo, cache, data, "--report", str(report), "--perfect", "PASS", "--below", "CHANGES")
        result = Path(str(report) + ".outcome").read_text()
        names = [files[str(r["file"])] for r in risks]
        record("result", case=label, files=names, verdict=result, report=report.read_text(encoding="utf-8"))
        print(label, len(checks), names, result, flush=True)


def summarize(path):
    events = [json.loads(row) for row in path.read_text(encoding="utf-8").splitlines()]
    results = {e["case"]: e for e in events if e["event"] == "result"}
    usage = {e["case"]: e["usage"] for e in events if e["event"] == "codex-result"}
    require(len(results) == len(usage) == 9, "Incomplete comparison")
    totals = {}
    repeat = "history" if "0-history" in results else "reuse"
    for side in ("base", "full", repeat):
        entries = [f"{i}-{side}" for i in range(3)]
        rows = [row for key in entries for row in usage[key]]
        counts = {name: sum(row[name] for row in rows)
                  for name in ("input_tokens", "cached_input_tokens", "output_tokens")}
        totals[side] = counts["input_tokens"] + counts["output_tokens"]
        print(side, counts, "total", totals[side])
        for key in entries:
            print(key, results[key]["verdict"], results[key]["files"])
    if repeat == "history":
        print("Both modes inspect every file. Compare verdicts and costs as repeated measurements.")
        return
    saved = totals["full"] - totals["reuse"]
    print(f"Saved {saved} / {totals['full']} on repeats ({saved / totals['full']:.1%})")
    both = totals["base"] + totals["full"]
    print(f"Saved {saved} / {both} including initial reviews ({saved / both:.1%})")
    print("Inspect answers for mechanisms, false positives and equivalent score decisions.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--model")
    parser.add_argument("--summarize", type=Path, help="Read a previous events.jsonl without calling a model")
    parser.add_argument("--live", action="store_true", help="Run nine isolated Codex reviews")
    args = parser.parse_args()
    if args.summarize:
        return summarize(args.summarize)
    if not args.live:
        print("No model calls. Supply --live for three paired trials and their baselines.")
        return
    if any(os.getenv(k, "").lower() not in ("", "false", "0") for k in ("CI", "GITHUB_ACTIONS", "TF_BUILD")):
        parser.error("Live comparisons are manual only")
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    folder = Path(tempfile.mkdtemp(prefix="health-", dir=parent))
    print(folder, flush=True)

    def record(event, **details):
        with (folder / "events.jsonl").open("a", encoding="utf-8") as log:
            print(json.dumps(dict(event=event, **details)), file=log)

    record("start", model=args.model)
    for case in range(3):
        with tempfile.TemporaryDirectory() as root:
            run_case(Path(root), case, args.model, record)


if __name__ == "__main__":
    main()
