"""Score reviewed Git blobs and write a Markdown report for a Kugg member (Python 3.9+)."""
import argparse
from collections import Counter, defaultdict
import json
from pathlib import Path
import subprocess
import sys

# Isolated Python omits the packaged script directory. Never import from the target checkout.
sys.path.insert(0, str(Path(__file__).resolve().parent))
import health_signals


def git(*args, data=None):
    return subprocess.check_output(["git", "--no-replace-objects", *args], input=data)


def head():
    return git("rev-parse", "--verify", "HEAD").decode().strip()


def inventory(commit):
    entries = {}
    for item in git("ls-tree", "-rlz", "--full-tree", commit).split(b"\0"):
        if not item:
            continue
        meta, path = item.split(b"\t", 1)
        mode, _, oid, size = meta.split()
        if mode.startswith(b"100"):
            entries[len(entries) + 1] = (path.decode(), oid, int(size))
    return entries


def classify(review, files):
    groups = {}
    for group in ("production", "tests", "other"):
        for span in review[group].split(","):
            if not span.strip():
                continue
            start, separator, end = span.partition("-")
            first, last = int(start), int(end if separator else start)
            if not 1 <= first <= last <= len(files):
                raise ValueError(f"Invalid file range {span}")
            for number in range(first, last + 1):
                if number in groups:
                    raise ValueError(f"File {number} classified twice")
                groups[number] = group
    if len(groups) != len(files):
        raise ValueError("Incomplete review. Missing file IDs: " + str(sorted(files.keys() - groups.keys())[:10]))
    return {i: group for i, group in groups.items() if group != "other"}


def source_blobs(files, groups):
    sizes = {files[i][1]: files[i][2] for i in groups}
    if not sizes or sum(sizes.values()) > 64 * 1024**2:
        raise ValueError("No reviewed source or source exceeds 64 MiB")
    data = git("cat-file", "--batch", data=b"".join(oid + b"\n" for oid in sizes))
    blobs, offset = {}, 0
    for oid, size in sizes.items():
        end = data.index(b"\n", offset)
        if data[offset:end].split() != [oid, b"blob", str(size).encode()]:
            raise ValueError("Unexpected Git object")
        blobs[oid] = (end + 1, end + 1 + size)
        offset = end + size + 2
    for number in sorted(groups):
        start, stop = blobs[files[number][1]]
        yield number, data[start:stop]


def text(value):
    if not isinstance(value, str) or not value.strip() or len(value.splitlines()) != 1:
        raise ValueError("Expected a non-empty single line")
    return value.strip()


def findings(items, lines):
    # Half-points avoid rounding a real deduction back to a passing score.
    if not isinstance(items, list):
        raise ValueError("Expected an array of findings")
    risks = {}
    for item in items:
        number, line = item["file"], item["line"]
        if type(number) is not int or type(line) is not int or number not in lines or not 1 <= line <= lines[number]:
            raise ValueError("Finding outside reviewed source")
        kind = text(item["kind"]).casefold()
        points = {"minor": 1, "severe": 3, "critical": 6}[item["severity"]]
        for field in ("impact", "fix", "verify"):
            text(item[field])
        if kind in {"long method", "deep nesting", "complex method", "bumpy road", "brain method"}:
            kind = "method complexity"
        key = (number, line, kind)
        if key not in risks or points > risks[key][0]:
            risks[key] = (points, item)
    return risks


def scores(lines, risks):
    costs = defaultdict(Counter)
    for (number, _, kind), (points, _) in risks.items():
        costs[number][kind] += points
    return {i: max(2, 20 - sum(min(8, n) for n in costs[i].values())) for i in lines}


def average(numbers, grades, lines):
    weight = sum(lines[i] for i in numbers)
    if not weight:
        return None
    earned = sum(grades[i] * lines[i] for i in numbers)
    return 10 if earned == 20 * weight else min(9.9, round(earned / (2 * weight), 1))


def report(commit, files, review, groups, lines, signals):
    risks = findings(review["findings"], lines)
    grades = scores(lines, risks)
    score = average(groups, grades, lines)
    dot = "🟢" if score == 10 else "🟡" if score >= 4 else "🔴"
    count = Counter(item["severity"] for _, item in risks.values())
    breakdown = " · ".join(f"{count[level]} {level}" for level in ("critical", "severe", "minor") if count[level])
    parts = ["## Summary", f"{dot} **Code Health {score:.1f}/10** · {len(groups)} files · {breakdown or 'No findings'}",
             "", text(review["summary"]), ""]
    for group in ("production", "tests"):
        numbers = [i for i in groups if groups[i] == group]
        rating = average(numbers, grades, lines)
        label = "—" if rating is None else f"{rating:.1f}/10"
        parts.append(f"- {group.title()} · {label} · {len(numbers)} files")
    parts += ["", f"Reviewed commit: {commit}", "", "## Coverage", text(review["evidence"])]
    if review["other"].strip():
        parts.append(f"Excluded {len(files) - len(groups)} entries ({review['other']}): {text(review['reason'])}")
    parts += [""] + signals
    if risks:
        parts += ["", "## Findings"]
    for (number, line, _), (_, item) in sorted(risks.items(), key=lambda pair: -pair[1][0]):
        path = text(files[number][0]).replace("`", "%60")
        parts += ["", f"### {item['severity']} · {item['kind']} · `{path}:{line}`",
                  item["impact"], "", "- Fix · " + item["fix"], "- Verify · " + item["verify"]]
    return "\n".join(parts) + "\n", not risks


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--report", type=Path)
    mode.add_argument("--scan", action="store_true", help="Read inventory classification on stdin and show local review leads")
    parser.add_argument("--perfect")
    parser.add_argument("--below")
    args = parser.parse_args()
    commit = head()
    files = inventory(commit)
    if not args.report and not args.scan:
        print(json.dumps({"commit": commit, "files": {i: entry[0] for i, entry in files.items()}}))
        return
    if args.report and (not args.perfect or not args.below or args.perfect == args.below):
        parser.error("Choose distinct outcomes for --perfect and --below")
    review = json.load(sys.stdin.buffer)
    if review["commit"] != commit:
        raise ValueError("Review does not match HEAD")
    groups = classify(review, files)
    lines, signals = health_signals.inspect_sources(source_blobs(files, groups), files, groups, health_signals.changes(git, commit))
    if head() != commit:
        raise ValueError("HEAD moved during review")
    if args.scan:
        sys.stdout.buffer.write(("\n".join(signals) + "\n").encode())
        return
    body, perfect = report(commit, files, review, groups, lines, signals)
    args.report.write_text(body, encoding="utf-8")
    Path(str(args.report) + ".outcome").write_text(args.perfect if perfect else args.below, encoding="utf-8")


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, AttributeError, OSError, subprocess.CalledProcessError) as error:
        sys.exit(f"Review incomplete: {error}")
