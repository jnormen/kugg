"""Summarize one fresh JUnit or TRX file for triage. Never decide the gate."""
from collections import Counter
import json
from pathlib import Path
import sys
import xml.etree.ElementTree as ET


def tag(node):
    return node.tag.rsplit("}", 1)[-1]


def checked_nodes(root, warnings):
    # Compare each suite with the change in the running case count since its
    # opening tag. An explicit stack also handles deeply nested runner output.
    cases = 0
    stack = [(root, None)]
    while stack:
        node, before = stack.pop()
        if before is not None:
            if cases - before != int(node.get("tests")):
                warnings.add("case count mismatch")
            continue
        name = tag(node)
        if name == "testcase":
            cases += 1
        if name in ("testsuite", "testsuites") and "tests" in node.attrib:
            stack.append((node, cases))
        stack.extend((child, None) for child in reversed(node))
        yield node, name


def summarize(raw):
    # Reject declarations and other encodings before parsing untrusted test output.
    xml = raw.decode("utf-8-sig")
    if "<!DOCTYPE" in xml or "<!ENTITY" in xml or "\0" in xml:
        raise ValueError()
    root = ET.fromstring(xml)
    kind = tag(root)
    if kind not in ("testsuite", "testsuites", "TestRun"):
        raise ValueError()
    trx = kind == "TestRun"
    counts, issues, warnings = Counter(), [], set()
    nodes = ((node, tag(node)) for node in root.iter()) if trx else checked_nodes(root, warnings)
    for node, name in nodes:
        if trx and name == "ResultSummary" and node.get("outcome") not in ("Completed", "Passed"):
            warnings.add("check runner summary")
        if not trx and name in ("testsuite", "testsuites"):
            for attr in ("failures", "errors"):
                if int(node.get(attr, "0")):
                    warnings.add("suite reports failures or errors")
        if name != ("UnitTestResult" if trx else "testcase"):
            continue
        if trx:
            state = {"Passed": "passed", "Failed": "failed", "NotExecuted": "skipped"}.get(node.get("outcome"), "unknown")
        else:
            tags = {tag(child) for child in node}
            if tags & {"error", "failure"}:
                state = "failed"
            elif "skipped" in tags:
                state = "skipped"
            elif (tags - {"system-out", "system-err"} or node.get("status", "run") not in ("run", "passed")
                  or node.get("result", "completed") not in ("completed", "passed") or "outcome" in node.attrib):
                state = "unknown"
            else:
                state = "passed"
        counts[state] += 1
        if state in ("failed", "unknown") and len(issues) < 6:
            # Only include the ordinal. Parameterized test names and messages may contain customer data.
            issues.append(sum(counts.values()))
    if trx:
        for node in root.iter():
            if tag(node) != "Counters":
                continue
            for key, actual in (("total", sum(counts.values())), ("failed", counts["failed"]), ("passed", counts["passed"])):
                if key in node.attrib and int(node.get(key)) != actual:
                    warnings.add("case count mismatch")
    if not counts or len(counts) == 1 and counts["skipped"]:
        warnings.add("no executed cases")
    return dict(format=kind, cases=dict(counts), inspectOrdinals=issues, warnings=sorted(warnings))


if __name__ == "__main__":
    try:
        if len(sys.argv) != 2 or not Path(sys.argv[1]).is_file():
            raise ValueError()
        with open(sys.argv[1], "rb") as source:
            data = source.read(16 * 1024**2 + 1)
        if len(data) > 16 * 1024**2:
            raise ValueError()
        print(json.dumps(summarize(data), separators=(",", ":")))
    except (OSError, ValueError, ET.ParseError):
        sys.exit("Unsupported or incomplete result. Inspect the runner's original evidence.")
