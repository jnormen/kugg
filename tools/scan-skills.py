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
            return name, len(data["issues"]), data["analysis_completeness"]["is_complete"], data.get("suppressed_count", 0)
        except (OSError, ValueError, KeyError, TypeError, subprocess.TimeoutExpired):
            return name, None, False, 0


rows = ["## SkillSpector · static checks", "", "| Skill | Status | Findings | Suppressed |", "| --- | --- | ---: | ---: |"]
with ThreadPoolExecutor(max_workers=4) as pool:
    for name, count, complete, suppressed in pool.map(scan, skills):
        status = "Failed" if count is None else "Complete" if complete else "Partial"
        if not complete or count:
            print(f"::warning::Skill scan · {name} · {status} · {count if count is not None else 'unknown'} findings")
        rows.append(f"| {name} | {status} | {count if count is not None else '—'} | {suppressed} |")
summary = "\n".join(rows) + "\n"
(output / "summary.md").write_text(summary, encoding="utf-8")
if "GITHUB_STEP_SUMMARY" in os.environ:
    with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as destination:
        destination.write(summary)
print(f"Processed {len(skills)} skills. See {output / 'summary.md'}")
