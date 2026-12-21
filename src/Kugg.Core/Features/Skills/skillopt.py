"""Run one bounded, proposal-only SkillOpt Sleep cycle for the selected project.

The cycle changes no file of the project or the skill. A proposal is left in proposal.md
for Kugg to offer: the owner applies it."""
import json
from pathlib import Path
from skillopt_sleep.config import SleepConfig
from skillopt_sleep.cycle import run_sleep_cycle
from skillopt_sleep.memory import apply_edits

spec = json.loads(Path("input.json").read_text(encoding="utf-8"))
config = SleepConfig()
config.data.update(
    backend=spec["cli"],
    model="" if spec["model"] in ("automatic", "auto") else spec["model"],
    transcript_source=spec["source"],
    invoked_project=spec["repository"],
    # Sleep's "invoked" scope also matches parent directories. Require the exact project.
    projects=[spec["repository"]],
    target_skill_path=str(Path("SKILL.md").resolve()),
    state_dir=str(Path("state").resolve()),
    evolve_memory=False,
    auto_adopt=False,
    lookback_hours=72,
    max_sessions_per_night=5,
    max_tasks_per_night=4,
    edit_budget=2,
)
report = run_sleep_cycle(config, dry_run=True).report
print(f'{spec["skill"]} · {report.n_sessions} sessions · {report.n_tasks} tasks')
if not report.n_tasks:
    print("No matching tasks in the last 72 hours. No changes proposed.")
else:
    print(f"Score {report.baseline_score:.3f} → {report.candidate_score:.3f} · estimated tokens {report.tokens_used}")
    if not report.accepted or not report.edits:
        print("No validated improvement.", report.no_edits_reason or report.gate_action)
    else:
        print("Proposed edits. Nothing changes until you apply them.")
        edits = [edit for edit in report.edits if edit.target == "skill"]
        base = Path("SKILL.md").read_text(encoding="utf-8")
        # SkillOpt's own function, so the proposed text is exactly what it scored.
        proposed, applied = apply_edits(base, edits)
        if applied and proposed.strip() != base.strip():
            Path("proposal.md").write_text(proposed, encoding="utf-8")
        for edit in report.edits:
            if edit.target != "skill":
                continue
            print(f"\n{edit.op} · {edit.rationale}")
            if edit.anchor:
                print("- " + edit.anchor)
            if edit.content:
                print("+ " + edit.content)
