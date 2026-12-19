"""Advisory static checks for the skills shipped by Kugg. Run from the solution root."""
from concurrent.futures import ThreadPoolExecutor
import json
import os
from pathlib import Path
import subprocess
import tempfile

root = Path("src/Kugg.Core/Boards").resolve()
output = Path("artifacts/skill-scan").resolve()
output.mkdir(parents=True, exist_ok=True)
skills = sorted(path.parent for path in root.rglob("SKILL.md"))
if not skills:
    raise SystemExit("No packaged skills found.")


def scan(folder):
    name = folder.relative_to(root).as_posix()
    report = output / (name + ".json")
    report.parent.mkdir(parents=True, exist_ok=True)
    report.unlink(missing_ok=True)
    with tempfile.TemporaryDirectory() as work:
        args = ["skillspector", "scan", str(folder), "--no-llm", "--format", "json", "--output", str(report)]
        baseline = Path(".skillspector", name + ".yaml").resolve()
        if baseline.is_file():
            args.extend(["--baseline", str(baseline), "--show-suppressed"])
        try:
            run = subprocess.run(args, cwd=work, timeout=120, capture_output=True)
            data = json.loads(report.read_text(encoding="utf-8"))
            if (run.returncode not in (0, 1) or not data["execution_successful"]
                    or data["metadata"]["llm_requested"] or data["metadata"]["skillspector_version"] != "2.13.0"):
                raise ValueError("unexpected scanner status")
            findings = [f"{issue['severity']} {issue['id']}" for issue in data["issues"]]
            reviewed = data["suppressed_count"]
            complete = data["analysis_completeness"]["is_complete"]
            if type(reviewed) is not int or reviewed < 0 or type(complete) is not bool:
                raise ValueError("invalid scanner counts or status")
            return name, "Complete" if complete else "Partial", findings, reviewed
        except (OSError, ValueError, KeyError, TypeError, subprocess.TimeoutExpired):
            return name, "Failed", [], 0


rows = ["| Skill | Status | New | Reviewed |", "| --- | --- | ---: | ---: |"]
new = reviewed = partial = failed = 0
with ThreadPoolExecutor(max_workers=4) as pool:
    for name, status, findings, accepted in pool.map(scan, skills):
        new += len(findings)
        reviewed += accepted
        partial += status == "Partial"
        failed += status == "Failed"
        if status != "Complete" or findings:
            details = ", ".join(sorted(set(findings)))
            message = f"Skill scan · {name} · {status}"
            if findings:
                message += f" · {len(findings)} new ({details})"
            print("::warning::" + message.replace("%", "%25").replace("\r", "%0D").replace("\n", "%0A"))
        counts = "— | —" if status == "Failed" else f"{len(findings)} | {accepted}"
        rows.append(f"| {name} | {status} | {counts} |")

totals = f"{len(skills)} skills · {new} new · {reviewed} reviewed · {partial} partial · {failed} failed"
summary = "\n".join(["## SkillSpector · static checks", "", totals, "",
                     "New findings are outside the reviewed baseline. Partial and failed scans leave gaps.", "",
                     *rows]) + "\n"
(output / "summary.md").write_text(summary, encoding="utf-8")
if "GITHUB_STEP_SUMMARY" in os.environ:
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as destination:
        destination.write(summary)
print(f"{totals}. See {output / 'summary.md'}")
