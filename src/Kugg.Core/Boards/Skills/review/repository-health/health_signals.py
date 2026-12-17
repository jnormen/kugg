"""Local review leads. Never import, execute or print target source."""
from collections import Counter, deque
from contextlib import redirect_stderr
from hashlib import blake2b
from importlib.metadata import version
import io
import re
import subprocess

try:
    import lizard
    LIZARD = version("lizard")
except ImportError:
    lizard = None
    LIZARD = "unavailable"

WINDOW = 6
LIMIT = 5
HIGH_CCN = 15
IMPORT = re.compile(rb"(?:using [\w.:]+;|import .+|from [\w.]+ import .+)$")
SUPPRESSION = re.compile(
    rb"(?i)(?:#\s*(?:pragma\s+warning\s+disable|nullable\s+disable|noqa|type:\s*ignore)|"
    rb"\b(?:eslint-disable|nosonar|nosec|nolint|suppresswarnings|suppressmessage)\b|@ts-(?:ignore|nocheck))")
SKIP = re.compile(rb"(?i)(?:\bskip\s*=|@(?:disabled|ignore|unittest\.skip|pytest\.mark\.skip)|"
                  rb"\b(?:it|test|describe)\.(?:skip|only)\s*\(|\[(?:ignore|explicit)\b)")


def repeated_blocks(content, number, seen):
    """Match exact windows after trimming indentation. Count adjacent matches as one lead."""
    window = deque(maxlen=WINDOW)
    previous = None
    ordinal = 0
    for line, raw in enumerate(io.BytesIO(content), 1):
        value = raw.strip()
        if len(value) < 5 or value.startswith((b"//", b"#", b"/*", b"* ", b"-- ")) or IMPORT.fullmatch(value):
            continue
        ordinal += 1
        window.append((line, value))
        if len(window) < WINDOW:
            continue
        start = window[0][0]
        key = blake2b(b"\n".join(value for _, value in window), digest_size=16).digest()
        original = seen.setdefault(key, (number, start, ordinal))
        if original[0] == number and original[2] > ordinal - WINDOW:
            previous = None
            continue
        if previous != (original[0], original[2]):
            yield original[0], original[1], number, start
        previous = (original[0], original[2] + 1)


def changes(git, commit):
    try:
        log = git("log", "-100", "--no-merges", "--no-renames", "--format=", "--name-only", "-z", commit, "--")
        return Counter(log.split(b"\0"))
    except subprocess.CalledProcessError:
        return None


def functions(path, content):
    if lizard is None:
        return None
    # Some readers report partial parsing on stderr instead of raising.
    warnings = io.StringIO()
    try:
        if lizard.get_reader_for(path) is None:
            return None
        with redirect_stderr(warnings):
            result = lizard.analyze_file.analyze_source_code(path, content.decode("utf-8-sig"))
        return None if warnings.tell() else result.function_list
    except Exception:  # An optional parser must never turn missing data into a clean result.
        return None


def inspect_sources(sources, files, groups, history):
    def location(number, line):
        path = files[number][0].replace("`", "%60").replace("\n", "%0A").replace("\r", "%0D")
        return f"`{path}:{line}` ({groups[number]})"

    seen, lines = {}, {}
    samples, totals = {}, Counter()
    complexity, touches = [], []

    def record(label, example):
        totals[label] += 1
        if totals[label] <= LIMIT:
            samples.setdefault(label, []).append(example)

    for number, content in sources:
        path = files[number][0]
        lines[number] = max(1, content.count(b"\n") + int(not content.endswith(b"\n")))
        if history is not None:
            touches.append((history[path.encode()], number))
        for first, start, second, end in repeated_blocks(content, number, seen):
            record("Repeated blocks", f"{location(first, start)} ↔ {location(second, end)}")
        for line, raw in enumerate(io.BytesIO(content), 1):
            if SUPPRESSION.search(raw):
                record("Suppression markers", location(number, line))
            if groups[number] == "tests" and SKIP.search(raw):
                record("Skipped or focused test markers", location(number, line))
        methods = functions(path, content)
        if methods is None:
            if lizard is not None:
                record("No function analysis", location(number, 1))
            continue
        totals["parsed"] += 1
        for method in methods:
            ccn = method.cyclomatic_complexity
            totals["functions"] += 1
            totals["ccn"] += ccn
            if ccn >= HIGH_CCN:
                totals["high"] += ccn
            if ccn >= HIGH_CCN or method.nloc > 60 or method.parameter_count >= 7:
                complexity.append((ccn, method.nloc, method.parameter_count, number, method.start_line))

    return lines, format_leads(location, totals, samples, complexity, touches if history is not None else None, len(groups))


def format_leads(location, totals, samples, complexity, touches, file_count):
    result = ["## Local checks", "Review leads only. Counts do not change the score."]
    for label in ("Repeated blocks", "Suppression markers", "Skipped or focused test markers"):
        result.append(f"- {label} · {totals[label]}")
        result.extend("  - " + example for example in samples.get(label, []))
    if touches is None:
        result.append("- Git history unavailable")
    else:
        result.append("- Most edited paths · up to 100 available non-merge commits")
        result.extend(f"  - {location(i, 1)} · {count} commits" for count, i in sorted(touches, reverse=True)[:LIMIT] if count)
    if lizard is None:
        result.append("- Lizard unavailable · complexity unmeasured")
        return result
    result.append(f"- Lizard {LIZARD} · {totals['parsed']}/{file_count} files · {totals['functions']} functions")
    if totals["ccn"]:
        result.append(f"- Share of cyclomatic complexity in functions with CCN ≥ {HIGH_CCN} · {totals['high'] / totals['ccn']:.1%}")
    else:
        result.append("- Complexity unmeasured")
    if complexity:
        result.append(f"- Functions to inspect · {len(complexity)}")
        for ccn, size, parameters, number, line in sorted(complexity, reverse=True)[:LIMIT]:
            result.append(f"  - {location(number, line)} · CCN {ccn} · NLOC {size} · parameters {parameters}")
    if totals["No function analysis"]:
        result.append("- Unsupported or unreadable files include " + ", ".join(samples["No function analysis"]))
    return result
