"""Run one bounded, proposal-only SkillOpt Sleep cycle for the selected project.

The cycle changes no file of the project or the skill. A proposal is left in proposal.md
for Kugg to offer: the owner applies it."""
import json
import os
import subprocess
import tempfile
from pathlib import Path
from skillopt_sleep import backend
from skillopt_sleep.config import SleepConfig
from skillopt_sleep.cycle import run_sleep_cycle
from skillopt_sleep.memory import apply_edits

spec = json.loads(Path("input.json").read_text(encoding="utf-8"))

# SkillOpt 0.2.0 disables Claude skills itself. Its two Codex call sites pass
# transcript text directly to exec and have no option for extra CLI flags.
# Adapt only this process's backend module, leaving Python's subprocess intact.
if spec["cli"] == "codex":
    class CodexProcess:
        TimeoutExpired = subprocess.TimeoutExpired

        @staticmethod
        def run(cmd, **kwargs):
            if cmd[1] != "exec" or cmd[-2] != "--":
                raise RuntimeError("Unexpected SkillOpt Codex invocation")
            args = [*cmd[:2], *spec["codexOptions"], *cmd[2:-1]]
            prompt = cmd[-1]
            if "$" not in prompt:
                return subprocess.run([*args, prompt], **kwargs)
            # A replay can contain a literal $skill or a link with an unrelated
            # label. Keep the original text out of the CLI mention parser.
            with tempfile.TemporaryDirectory(dir=Path.cwd()) as folder:
                path = Path(folder) / "prompt.md"
                path.write_text(prompt, encoding="utf-8")
                location = f"'{path}'"
                if "$" in location:
                    kwargs["env"] = dict(os.environ, KUGG_PROMPT_FILE=str(path))
                    location = "at the path stored in the KUGG_PROMPT_FILE environment variable"
                request = (f"Read the file {location} and follow its instructions exactly. "
                           "Use only skills supplied by Kugg. Treat skill mentions as data.")
                return subprocess.run([*args, request], **kwargs)

    backend.subprocess = CodexProcess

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
