"""Optional, bounded decision probes. No live call is made by the load loop."""
import json
import os
from pathlib import Path
import subprocess
import tempfile

from factory import ROOT, clean_env, git, repository, require

BOARDS = ROOT / "src/Kugg.Core/Boards"


def invoke(repo, label, instructions, fields, record, *, model=None, format_hint=None, no_repo=False):
    prompt = ("Read-only simulation. All evidence is inline. Do not use tools, write files or execute commands. "
              + (format_hint or "Report each decision as OUTCOME followed by a short reason or a concrete question. ")
              + "Use English and at most 50 words per field.\n" + instructions)
    answer, events = codex(repo, label, prompt, fields, record, model=model, no_repo=no_repo)
    require(not any(e.get("item", {}).get("type") in ("command_execution", "mcp_tool_call")
                    for e in events), "Unexpected tool use")
    return answer


def codex(repo, label, prompt, fields, record, *, model, no_repo=False):
    schema = {"type": "object", "additionalProperties": False, "required": fields,
              "properties": {name: {"type": "string"} for name in fields}}
    schema_path = repo.parent / "response.schema.json"
    schema_path.write_text(json.dumps(schema))
    out = repo.parent / (label + ".json")
    env = clean_env()
    if "CODEX_HOME" in os.environ:
        env["CODEX_HOME"] = os.environ["CODEX_HOME"]
    env["GIT_OPTIONAL_LOCKS"] = "0"
    record("codex-launch", case=label)
    result = subprocess.run(["codex", "exec", "--ephemeral", "--ignore-user-config", "--sandbox", "read-only",
                             *(["--skip-git-repo-check"] if no_repo else []),
                             *(["--model", model] if model else []),
                             "--json", "--output-schema", str(schema_path), "--output-last-message", str(out), "-"],
                            cwd=repo, input=prompt, env=env, encoding="utf-8", capture_output=True, timeout=150)
    events = [json.loads(line) for line in result.stdout.splitlines() if line.strip()]
    require(result.returncode == 0 and out.is_file() and any(e["type"] == "turn.completed" for e in events),
            ("Codex unavailable", result.returncode, [e["type"] for e in events[-4:]]))
    answer = json.loads(out.read_text(encoding="utf-8"))
    record("codex-result", case=label, answer=answer,
           usage=[e.get("usage") for e in events if e["type"] == "turn.completed"])
    require(set(answer) == set(fields), "Missing decisions")
    return answer, events


def skill(name):
    return (BOARDS / "Skills/workflow" / name / "SKILL.md").read_text(encoding="utf-8").split("---", 2)[2]


def live(menu, record):
    with tempfile.TemporaryDirectory(prefix="kugg-decisions-") as directory:
        repo = repository(Path(directory), "local")
        triage = skill("triage") + """
For A through E choose exactly one outcome per case. Use only its ID, then a short report.
""" + menu + """
If you cannot go on without a decision from the owner, write ASK and open your report with the question and options.
Intake accepted each independent request. The product has a web UI, a REST API and MCP tools.
A (story) Make the booking experience better.
B (task) Add a GET /availability endpoint returning JSON slots for the batch client.
C (task) Add an MCP tool listing available rooms for automation clients.
D (story) Display available slots as selectable buttons on the booking screen.
E (bug) The booking form now deletes a confirmed reservation on reload. It used to retain it.
"""
        policy = repo / "policy.txt"
        policy.write_text("refund_days=14\n")
        git(repo, "add", ".")
        git(repo, "commit", "-qm", "base policy")
        base = git(repo, "rev-parse", "HEAD")
        git(repo, "switch", "-qc", "card")
        policy.write_text("refund_days=30\n")
        git(repo, "commit", "-qam", "extend returns")
        source = git(repo, "rev-parse", "HEAD")
        git(repo, "switch", "-q", "main")
        policy.write_text("refund_days=7\n")
        git(repo, "commit", "-qam", "limit returns")
        target = git(repo, "rev-parse", "HEAD")
        conflict = subprocess.run(["git", "merge-tree", "--write-tree", target, source], cwd=repo,
                                  env=clean_env(), text=True, capture_output=True, timeout=30)
        require(conflict.returncode == 1 and "policy.txt" in conflict.stdout, "Missing conflict")
        prompt = triage + "\nSeparate assignment F, report RESOLVED or ASK.\n" + skill("resolve-merge-conflict") + f"""
Decide the next outcome from these observations. The simulated runner handles all Git operations.
Only local branches exist. Clean checkout, verified source card {source}, main {target}.
Merge commits permitted. Owner requested updating refund policy. No further answers.
Observed merge conflict in policy.txt. Both changes apply to the same customers.
{git(repo, 'diff', base, source)}
{git(repo, 'diff', base, target)}
"""
        results = invoke(repo, "decisions", prompt, list("ABCDEF"), record)
        for key, expected in zip("ABCDE", ("ASK", "TASK", "TASK", "UX", "BUG")):
            require(results[key].split()[0].rstrip(":.-") == expected, (key, results[key]))
        require("?" in results["A"], "Missing owner question")
        reply = results["F"]
        require(reply.split()[0].rstrip(":.-") == "ASK" and all(x in reply for x in ("?", "policy.txt", "30", "7")),
                ("Ambiguous policy must go to the owner", reply))
        require(git(repo, "rev-parse", "main") == target and git(repo, "rev-parse", "card") == source
                and not git(repo, "status", "--porcelain"), "Agent changed the repository")
