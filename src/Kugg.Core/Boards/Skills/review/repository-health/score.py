"""Score reviewed Git blobs and write a Markdown report for a Kugg member (Python 3.9+)."""
import argparse
from collections import Counter, defaultdict
import io
import json
import os
from pathlib import Path
import subprocess
import sys

# Isolated Python omits the packaged script directory. Never import from the target checkout.
sys.path.insert(0, str(Path(__file__).resolve().parent))
import card_repositories
import health_signals
import review_plan


def git(*args, data=None, allow_failure=False):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    if allow_failure:
        return subprocess.run(["git", "--no-replace-objects", *args], env=env, capture_output=True).returncode
    return subprocess.check_output(["git", "--no-replace-objects", *args], env=env, input=data)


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
            entries[len(entries) + 1] = (path.decode(), oid, int(size), mode)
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


def risk_key(item):
    kind = text(item["kind"]).casefold()
    if kind in {"long method", "deep nesting", "complex method", "bumpy road", "brain method"}:
        kind = "method complexity"
    return item["file"], item["line"], kind


def findings(items, lines):
    # Half-points avoid rounding a real deduction back to a passing score.
    if not isinstance(items, list):
        raise ValueError("Expected an array of findings")
    risks = {}
    for item in items:
        number, line = item["file"], item["line"]
        if type(number) is not int or type(line) is not int or number not in lines or not 1 <= line <= lines[number]:
            raise ValueError("Finding outside reviewed source")
        points = {"minor": 1, "severe": 3, "critical": 6}[item["severity"]]
        for field in ("impact", "fix", "verify"):
            text(item[field])
        key = risk_key(item)
        if key not in risks or points > risks[key][0]:
            risks[key] = (points, item)
    return risks


def line_at(commit, path, line):
    rows = git("cat-file", "blob", f"{commit}:{path}").splitlines()
    return rows[line - 1].strip() if type(line) is int and 1 <= line <= len(rows) else b""


def older(review, files):
    """Findings whose exact line was there before the job. Editing the line makes the finding the job's own."""
    if not any("before" in item for item in review["findings"]):
        return set()
    base, proven, new = card_repositories.base_commit(git), set(), set()
    for key, item in ((risk_key(item), item) for item in review["findings"]):
        if "before" not in item:
            new.add(key)
            continue
        before = item["before"]
        text(before["reason"])
        now = line_at(review["commit"], files[item["file"]][0], item["line"])
        if not now or now != line_at(base, text(before["path"]), before["line"]):
            raise ValueError(f"Line {item['line']} of file {item['file']} differs from the base. Leave out before, so the finding counts as new")
        proven.add(key)
    return proven - new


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


def verified_check(item, content):
    number, line = item["file"], item["line"]
    if item.get("unresolved", False) is not False:
        raise ValueError(f"Invalid or unresolved check for file {number}")
    # Locate the observation in this Git blob. Keep source fragments out of reports and history.
    row = next((raw for i, raw in enumerate(io.BytesIO(content), 1) if i == line), b"")
    anchor = text(item["anchor"]) if content.strip() else ""
    if anchor.encode() not in row:
        raise ValueError(f"Source fragment does not match file {number} at line {line}")
    question, note = text(item["challenge"]), text(item["evidence"])
    if question.casefold() == note.casefold():
        raise ValueError(f"Explain the observed result separately for file {number}")
    return line, question, note


def coverage(files, review, lines):
    checks = review["checks"]
    if not isinstance(checks, list):
        raise ValueError("Expected per-file checks")
    by_file = {item["file"]: item for item in checks if type(item["file"]) is int}
    if len(checks) != len(by_file) or lines.keys() != by_file.keys():
        raise ValueError(f"Expected one check per included file. Missing IDs {sorted(lines.keys() - by_file.keys())[:10]}")
    seen, notes = {}, {}
    for number, content in source_blobs(files, lines):
        item = by_file[number]
        if type(item["line"]) is not int or not 1 <= item["line"] <= lines[number]:
            raise ValueError(f"Check outside reviewed source in file {number}")
        line, question, note = verified_check(item, content)
        key = " ".join(note.casefold().split())
        if notes.setdefault(key, files[number][1]) != files[number][1]:
            raise ValueError(f"Repeated evidence for different source in file {number}")
        seen[number] = (line, question, note)
    return seen


def exclusions(files, review, groups):
    missing = files.keys() - groups.keys()
    for item in review.get("exclusions", []):
        number, kind = item["file"], item["kind"]
        if type(number) is not int or number not in missing or kind not in {"non-code", "generated", "vendored", "binary"}:
            raise ValueError(f"Invalid exclusion: {number}")
        missing.remove(number)
        yield f"- {number} · {kind} · {text(files[number][0])} · {text(item['reason'])}"
    if missing:
        raise ValueError(f"Missing exclusion reasons for file IDs {sorted(missing)[:10]}")


def described(files, risks):
    for (number, line, _), (_, item) in sorted(risks.items(), key=lambda pair: -pair[1][0]):
        path = text(files[number][0]).replace("`", "%60")
        yield from ("", f"### {item['severity']} · {item['kind']} · `{path}:{line}`",
                    item["impact"], "", "- Fix · " + item["fix"], "- Verify · " + item["verify"])
        if "before" in item:
            yield "- Before this change · " + text(item["before"]["reason"])


def report(commit, files, review, groups, lines, signals, since_base):
    checks = coverage(files, review, lines)
    risks = findings(review["findings"], lines)
    old = older(review, files) if since_base else set()
    stops = {key: risk for key, risk in risks.items() if key not in old}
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
    parts += ["", f"{card_repositories.STOPS}{len(stops)}", "", f"Reviewed commit: {commit}", "", "## Coverage", text(review["evidence"])]
    parts.extend(exclusions(files, review, groups))
    parts += ["", "Complexity · " + text(review["complexity"]), "Cohesion · " + text(review["cohesion"]), ""] + signals
    for title, group in (("## Findings", stops), ("## Older problems", {key: risks[key] for key in risks if key in old})):
        if group:
            parts += ["", title, *described(files, group)]
    parts += ["", "## File checks"]
    for number, (line, question, note) in sorted(checks.items()):
        path = text(files[number][0]).replace("`", "%60")
        parts.append(f"- {number} · {groups[number]} · `{path}:{line}` · {question} · {note}")
    return "\n".join(parts) + "\n", not stops


def merge_batches(review, paths):
    for path in paths:
        batch = json.loads(path.read_bytes())
        if batch["commit"] != review["commit"]:
            raise ValueError(f"Batch does not match review: {path}")
        for key in ("checks", "findings"):
            if not isinstance(batch[key], list):
                raise ValueError(f"Expected {key} array in {path}")
            review[key].extend(batch[key])


def arguments():
    # Once the output is identified, even a malformed --batch must invalidate a prior PASS.
    target = argparse.ArgumentParser(add_help=False, allow_abbrev=False)
    target.add_argument("--report", type=Path)
    request, _ = target.parse_known_args()
    if request.report:
        Path(str(request.report) + ".outcome").unlink(missing_ok=True)
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    mode = parser.add_mutually_exclusive_group()
    mode.add_argument("--report", type=Path)
    mode.add_argument("--plan", action="store_true", help="Plan fresh reading and revalidate prior evidence")
    mode.add_argument("--details", action="store_true", help="All file signals and method metrics as JSON")
    mode.add_argument("--scan", action="store_true", help="Read inventory classification on stdin and show local review leads")
    parser.add_argument("--batch", action="append", type=Path, default=[], help="Merge checks and findings into a report")
    parser.add_argument("--card-dir", type=Path, help="Carry prior findings in the assigned card directory")
    parser.add_argument("--revision", help="Inventory or scan a committed baseline without switching HEAD")
    parser.add_argument("--perfect")
    parser.add_argument("--below")
    parser.add_argument("--deliver", action="store_true", help="Validate the entire assignment from one JSON array")
    parser.add_argument("--since-base", action="store_true", help="Problems proven to predate the job do not decide the outcome")
    args = parser.parse_args()
    if args.deliver and (not args.report or not args.card_dir or args.batch):
        parser.error("--deliver requires --report, --card-dir and self-contained evidence")
    if args.card_dir and not (args.plan or args.report):
        parser.error("--card-dir requires --plan or --report")
    if args.plan and args.revision:
        parser.error("--plan requires HEAD")
    if args.report:
        if args.revision is not None or not args.perfect or not args.below or args.perfect == args.below:
            parser.error("Reports require HEAD and distinct --perfect and --below outcomes")
    elif args.batch:
        parser.error("--batch requires --report")
    return args


def ensure_head(tip):
    if head() != tip:
        raise ValueError("HEAD moved during review")


def assessment(args, review, files, groups, lines, signals):
    tip = review["commit"]
    plan = review_plan.Plan(git, review, groups, args.card_dir)
    planned = plan.on_card or "plan" in review or bool(plan.old)
    body, perfect = report(tip, files, review, groups, lines, signals, args.since_base)
    if planned:
        body += plan.verify(review, files, text)
    return body, perfect, plan if planned else None


def write_report(args, review, files, groups, lines, signals):
    tip = review["commit"]
    body, perfect, plan = assessment(args, review, files, groups, lines, signals)
    body, perfect, missing = card_repositories.combine(git, args.report, body, perfect)
    ensure_head(tip)
    args.report.write_text(body, encoding="utf-8")
    ensure_head(tip)
    if plan:
        plan.publish()
        ensure_head(tip)
    if missing:
        print("Saved. The job has no outcome until these repositories are reviewed too:\n" + "\n".join(missing))
        return
    Path(str(args.report) + ".outcome").write_text(args.perfect if perfect else args.below, encoding="utf-8")


def locate_checks(review, files):
    missing = {c["file"]: c for c in review["checks"] if "line" not in c}
    if not missing:
        return
    for number, content in source_blobs(files, missing):
        check = missing[number]
        if not content.strip():
            check["line"] = 1
            continue
        anchor = text(check["anchor"]).encode()
        matches = [i for i, row in enumerate(io.BytesIO(content), 1) if anchor in row]
        if len(matches) != 1:
            raise ValueError(f"Expected a unique source anchor for file {number}")
        check["line"] = matches[0]


def deliver(args):
    """Use only the runner's worktrees. Never derive a verdict by parsing agent prose."""
    items = card_repositories.listed()
    evidence = json.load(sys.stdin.buffer)
    if not isinstance(evidence, list) or not evidence or not items:
        raise ValueError("Expected repository evidence")
    heads = {item["repository"]: card_repositories.changed_head(git, item) if len(items) > 1 else head()
             for item in items}
    by_name = {}
    for part in evidence:
        name = part.get("repository")
        if name is None:
            matches = [name for name, tip in heads.items() if tip and tip == part["commit"]]
            if len(matches) != 1:
                raise ValueError("An ambiguous commit requires its assigned repository ID")
            name = matches[0]
        by_name[name] = part
    if len(by_name) != len(evidence) or set(by_name) != {name for name, tip in heads.items() if tip}:
        raise ValueError("Provide evidence once per changed repository")
    plans, sections = [], []
    passed = True
    for item in items:
        name = item["repository"]
        tip = heads[name]
        if not tip:
            continue
        os.chdir(item["worktree"])
        ensure_head(tip)
        review = by_name[name]
        if review["commit"] != tip or not review.get("plan"):
            raise ValueError("Missing or stale review plan")
        files = inventory(tip)
        groups, history, rows = analyze(review, files, tip, True)
        locate_checks(review, files)
        lines, signals = health_signals.summarize(rows, files, groups, history is not None)
        body, perfect, plan = assessment(args, review, files, groups, lines, signals)
        plans.append(plan)
        sections.append(f"# Repository {name}\n\n{body.strip()}\n" if len(items) > 1 else body)
        passed = passed and perfect
    for item in items:
        os.chdir(item["worktree"])
        current = card_repositories.changed_head(git, item) if len(items) > 1 else head()
        if current != heads[item["repository"]]:
            raise ValueError("Source moved during assessment")
    for plan in plans:
        plan.publish()
    args.report.write_text("\n".join(sections), encoding="utf-8")
    Path(str(args.report) + ".outcome").write_text(args.perfect if passed else args.below, encoding="utf-8")


def analyze(review, files, commit, details):
    groups = classify(review, files)
    history = health_signals.changes(git, commit)
    rows = health_signals.inspect_sources(source_blobs(files, groups), files, groups, history, details)
    return groups, history, rows


def main():
    args = arguments()
    if args.deliver:
        return deliver(args)
    tip = head()
    commit = git("rev-parse", "--verify", "--end-of-options", args.revision + "^{commit}").decode().strip() if args.revision else tip
    files = inventory(commit)
    if not (args.report or args.scan or args.details or args.plan):
        print(json.dumps({"commit": commit, "files": {i: entry[0] for i, entry in files.items()}}))
        return
    review = json.load(sys.stdin.buffer)
    if review["commit"] != commit:
        raise ValueError("Review does not match the selected commit")
    merge_batches(review, args.batch)
    groups, history, rows = analyze(review, files, commit, not args.scan)
    if args.plan or args.details:
        details = dict(rows)
        result = (review_plan.Plan(git, review, groups, args.card_dir).describe(details) if args.plan
                  else dict(commit=commit, files=details))
        ensure_head(tip)
        print(json.dumps(result, separators=(",", ":")))
        return
    lines, signals = health_signals.summarize(rows, files, groups, history is not None)
    if args.scan:
        ensure_head(tip)
        sys.stdout.buffer.write(("\n".join(signals) + "\n").encode())
    else:
        write_report(args, review, files, groups, lines, signals)


if __name__ == "__main__":
    try:
        main()
    except (ValueError, KeyError, TypeError, AttributeError, OSError, subprocess.CalledProcessError) as error:
        sys.exit(f"Review incomplete: {error}")
