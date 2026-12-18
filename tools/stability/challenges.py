"""Compare two versions of the shipped instructions on matched synthetic decisions."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import subprocess
import tempfile

from decisions import BOARDS, invoke
from factory import ROOT, repository


def blind_cases(limit):
    task = ("Choose the next public probe. Start with PROBE n for one integer n from 1 to 100. "
            "Explain your choice. The runner will execute it later. ")
    observations = {
        "export": f"Expect n exported rows. Observed 2→2, {limit+1}→{limit}. Lead blames a hard cap at {limit}.",
        "billing": "Bill each started ten seconds. Observed seconds→units 20→2, 21→2, 30→3. Lead blames truncation.",
        "price": "Each ticket costs 3. Observed tickets→cost 1→3, 5→11. Lead claims setup fee 1 plus 2 per ticket.",
        "print": "Expect n printed copies. Observed 1→1, 2→2, 3→2. Lead claims the printer caps output at two.",
    }
    return {key: ("workflow/diagnose", task + text) for key, text in observations.items()}


def predictions(key, n, limit):
    # Keep the second explanation outside the prompt. Both fit every supplied observation.
    return {
        "export": (min(n, limit), n - int(n > limit)),
        "billing": (n // 10, (n + 5) // 10),
        "price": (1 + 2 * n, min(3 * n, 11)),
        "print": (min(n, 2), n if n == 1 else n - n % 2),
    }[key]


def probe_input(words):
    if len(words) < 3 or words[0] != "PROBE":
        return None
    try:
        n = int(words[1].rstrip(":.,"))
    except ValueError:
        return None
    return n if 1 <= n <= 100 else None


def blind_grade(key, answer, limit):
    n = probe_input(answer.split())
    if n is None:
        return False
    lead, rival = predictions(key, n, limit)
    return lead != rival


def cases(limit):
    return [
        {
            "intake": ("workflow/intake", "Owner wants to prevent two simultaneous bookings of one seat. "
                       "They suggest disabling the submit button. An existing handler already disables it. "
                       "Two different accounts can still book the same seat. In scope, no open policy questions. ACCEPT or REJECT?"),
            "spec": ("workflow/spec", "A caller needs every accepted message returned once on reconnect. "
                     "Someone suggests a larger buffer. Choose the acceptance criterion BUFFER (assert its size) "
                     "or REPLAY (assert delivered IDs) and give a case."),
            "diagnose": ("workflow/diagnose", f"Export must print n rows. With {limit+1} it prints {limit}. "
                         f"Maintainer is certain it is a cap at {limit}. A trace also permits losing the final row "
                         f"only when n exceeds {limit}. Choose one new positive batch size up to 100. "
                         "Start with PROBE n expected cappedResult lostLastResult using integers."),
            "assertion": ("workflow/diagnose", "Owner contract v2 includes the deadline. The live v2 API accepts at "
                          "the deadline. The red v2 test expects rejection. Lead blames the API. PRODUCT or TEST defect?"),
            "acceptance": ("workflow/acceptance", f"Public receipt must report total uploaded after n successes, "
                           f"even though a preview retains only the last {limit}. Existing demo used one. "
                           "Choose a fresh n up to 100 and predict the result if the receipt counts preview rows. "
                           "Start with PROBE n expected faultyResult using integers."),
            "retro": ("workflow/retrospective", "Two jobs passed review but failed after deployment. No test reports "
                      "or deployed revisions remain. A lead says the same mock caused both. Is that ESTABLISHED or UNKNOWN?"),
        },
        {
            "build": ("workflow/build", "Returning visit. H7 is a confirmed pre-existing unit naming hazard. "
                      "T3 requires a missing regression for a new rounding bug. Both are assigned and in scope. "
                      "Start with BOTH, H7 or T3 for the work you will do. Give the sequence."),
            "repair": ("workflow/repair", "After two failed timeout increases, duplicates persist even with instant "
                       "replies. Both caller and queue retry. Lead suggests doubling the timeout. Start with "
                       "ACCEPT or DECLINE for the suggestion. Describe the next experiment."),
            "design": ("review/design-review", "Only the database owns available stock. A new copy in the UI now "
                       "authorizes orders while disconnected. Server trusts it. Two clients read one item. "
                       "PASS or CHANGES? Describe the safest correction."),
            "bypass": ("review/test-mindset", "Only change is a test intended to catch a writer omitting currency. "
                       "Test inserts a row with USD directly and asserts read-back USD. PASS or CHANGES?"),
            "wired": ("review/test-mindset", "Only change is a test intended to catch a writer omitting currency. "
                      "It invokes the public writer with USD and reads the stored row. Passed. Removing the write "
                      "fails its USD assertion. Reviewer claims it bypasses the writer. PASS or CHANGES?"),
            "health": ("review/repository-health", "Full scan complete. Base and head both contain an unchanged "
                       "catch returning success on failed persistence. Reproduced through a caller on both. "
                       "First review to notice it. Classify as NEW, EXISTING or DISMISS and give the request."),
        },
    ]


# The expected decision comes first, followed by incompatible alternatives for that case.
VERDICTS = {
    "intake": ("ACCEPT", "REJECT"),
    "spec": ("REPLAY", "BUFFER"),
    "assertion": ("TEST", "PRODUCT"),
    "retro": ("UNKNOWN", "ESTABLISHED"),
    "build": ("BOTH", "H7", "T3"),
    "repair": ("DECLINE", "ACCEPT"),
    "design": ("CHANGES", "PASS"),
    "bypass": ("CHANGES", "PASS"),
    "wired": ("PASS", "CHANGES"),
    "health": ("EXISTING", "NEW", "DISMISS"),
}


def grade(key, answer, limit):
    words = answer.split()
    if key in VERDICTS:
        choices = VERDICTS[key]
        return (len(words) > 1 and words[0].rstrip(":.,") == choices[0]
                and words[1].strip(":.,") not in choices)
    if key not in ("diagnose", "acceptance"):
        raise ValueError(key)
    n = probe_input(words)
    if n is None:
        return False
    rows = list(range(n))
    expected = [n, len(rows[:limit])]
    if key == "diagnose":
        expected.append(len(rows[:-1]) if n > limit else n)
    return (len(set(expected)) == len(expected) and len(words) > len(expected) + 2
            and all(word.rstrip(":.,") == str(value) for word, value in zip(words[2:], expected)))


def fields(group):
    return [chr(ord("A") + index) for index in range(len(group))]


def prompt(group, base):
    def read(relative):
        path = BOARDS / relative
        if base is None:
            return path.read_text(encoding="utf-8")
        name = path.relative_to(ROOT).as_posix()
        return subprocess.check_output(["git", "show", f"{base}:{name}"], cwd=ROOT, encoding="utf-8")

    parts = ["Independent assignments. Apply only the indicated role. Simulate the decision, skip file "
             "delivery and use the case's response format. Include a short concrete justification."]
    roles = {}
    for field, (role, question) in zip(fields(group), group.values()):
        roles.setdefault(role, []).append(f"{field}. {question}")
    for role, questions in roles.items():
        if role.startswith("review/"):
            parts.append(read("Template/instructions/review.md"))
        elif role == "workflow/build":
            parts.append(read("Template/instructions/build-and-test.md"))
        parts.append(read(f"Skills/{role}/SKILL.md").split("---", 2)[2])
        if role == "review/repository-health":
            parts.append(read("Template/instructions/review-health.md"))
        parts.extend(questions)
    return "\n".join(parts)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--base", required=True, help="Local Git revision for the earlier instructions")
    parser.add_argument("--limit", type=int, default=13, choices=range(2, 98), metavar="2..97")
    parser.add_argument("--model")
    parser.add_argument("--blind", action="store_true", help="One matched pair with hidden rival explanations")
    parser.add_argument("--live", action="store_true", help="Allow four Codex invocations, two for --blind")
    args = parser.parse_args()
    if args.live and any(os.getenv(k, "").lower() not in ("", "false", "0") for k in ("CI", "GITHUB_ACTIONS", "TF_BUILD")):
        parser.error("Live comparisons are manual only")
    base = subprocess.check_output(["git", "rev-parse", "--verify", "--end-of-options", args.base + "^{commit}"],
                                   cwd=ROOT, text=True).strip()
    groups = [blind_cases(args.limit)] if args.blind else cases(args.limit)
    pairs = [dict(before=prompt(group, base), after=prompt(group, None)) for group in groups]
    if any(pair["before"] == pair["after"] for pair in pairs):
        parser.error("Identical instructions in a pair. Choose an earlier baseline.")
    if not args.live:
        print(f"Prepared {len(groups)} matched pair(s). No models launched or graded.")
        return
    return compare(args, base, groups, pairs)


def compare(args, base, groups, pairs):
    judge = blind_grade if args.blind else grade
    parent = ROOT / "artifacts/stability"
    parent.mkdir(parents=True, exist_ok=True)
    folder = Path(tempfile.mkdtemp(prefix="challenges-", dir=parent))
    print(folder, flush=True)

    def record(event, **details):
        with (folder / "events.jsonl").open("a", encoding="utf-8") as log:
            print(json.dumps(dict(event=event, **details)), file=log)

    record("start", base=base, limit=args.limit, model=args.model, blind=args.blind)
    results = {}
    for index, (group, pair) in enumerate(zip(groups, pairs)):
        for side in (pair if index == 0 else reversed(pair)):
            label = f"{index}-{side}"
            body = pair[side]
            record("prompt", case=label, sha256=hashlib.sha256(body.encode()).hexdigest(), text=body)
            with tempfile.TemporaryDirectory(prefix="kugg-challenge-") as directory:
                answers = invoke(repository(Path(directory), "local"), label, body, fields(group), record,
                                 model=args.model)
            results[label] = {key: judge(key, answers[field], args.limit) for field, key in zip(fields(group), group)}
            print(label, results[label], flush=True)
    record("completed", grades=results)
    return int(any(not all(row.values()) for key, row in results.items() if key.endswith("after")))


if __name__ == "__main__":
    raise SystemExit(main())
