"""Disposable Kugg server and HTTP probes. All agent programs are local fixtures."""
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import json
import os
import re
from pathlib import Path
import shutil
import socket
import subprocess
import sys
import tempfile
import threading
import time
from urllib.error import HTTPError
from urllib.request import build_opener, ProxyHandler, Request

ROOT = Path(__file__).resolve().parents[2]
SERVER = ROOT / "src/Kugg.Server/bin/Release/net11.0/Kugg.Server.dll"
AGENT = ROOT / "tests/Kugg.TestAgent/bin/Release/net11.0/Kugg.TestAgent.dll"
SPACE = "demo-workspace"
ENTRY = SPACE + "/orchestrator"


def require(condition, detail):
    if not condition:
        raise AssertionError(str(detail))


def run_agent(assign):
    prompt = Path(re.search(r"Read the file '(.+?)' and follow", " ".join(sys.argv)).group(1))
    role = prompt.name.removesuffix(".prompt.txt")
    root = Path(__file__).resolve().parent.parent
    require((root / "state") in prompt.resolve().parents and root in Path.cwd().resolve().parents,
            "Outside disposable factory")
    outcome, report = assign(role, prompt.parent, root)
    (prompt.parent / (role + ".md")).write_text(report)
    if outcome:
        (prompt.parent / (role + ".md.outcome")).write_text(outcome)


def clean_env():
    keep = "HOME USER PATH TMPDIR TMP TEMP USERPROFILE SYSTEMROOT LANG LOCALAPPDATA APPDATA PATHEXT DOTNET_ROOT"
    return {**{k: os.environ[k] for k in keep.split() if k in os.environ},
            "GIT_CONFIG_NOSYSTEM": "1", "GIT_CONFIG_GLOBAL": os.devnull, "GIT_TERMINAL_PROMPT": "0"}


def git(repo, *args):
    return subprocess.run(["git", *args], cwd=repo, env=clean_env(), text=True, check=True,
                          capture_output=True, timeout=30).stdout.strip()


def repository(root, name):
    repo = root / name
    repo.mkdir()
    git(repo, "init", "-q", "-b", "main")
    git(repo, "config", "user.name", "Kugg stability")
    git(repo, "config", "user.email", "stability@example.invalid")
    (repo / "docs").mkdir()
    (repo / "docs/README.md").write_text(f"# Greeting service {name}\n")
    git(repo, "add", ".")
    git(repo, "commit", "-qm", "base")
    return repo


def board_of(job):
    progress = job["workflow"]
    return progress.get("currentWorkspace") or progress["workspace"]


def parallel(items, action):
    with ThreadPoolExecutor(max_workers=len(items)) as pool:
        return list(pool.map(action, items))


class Factory:
    def __init__(self, root, log, *, require_git=True):
        self.root, self.log = root, log
        self.home = root / "state"
        tools = root / "bin"
        tools.mkdir(exist_ok=True)
        # Do not let a missing fixture fall through to a real provider.
        require(shutil.which("dotnet"), "Missing dotnet")
        if require_git:
            require(shutil.which("git"), "Missing git")
        for name in ("codex", "trivy", "gitleaks"):
            if os.name == "nt":
                (tools / (name + ".cmd")).write_text(f'@echo off\ndotnet "%KUGG_TEST_AGENT_DLL%" {name} %*\n')
            else:
                shim = tools / name
                shim.write_text(f'#!/bin/sh\nexec dotnet "$KUGG_TEST_AGENT_DLL" {name} "$@"\n')
                shim.chmod(0o700)
        self.env = dict(clean_env(), KUGG_FACTORY_HOME=str(self.home), AI_AGENT="codex",
                        KUGG_TEST_AGENT_DLL=str(AGENT), KUGG_SKILLSPECTOR=str(tools / "absent"),
                        PATH=str(tools) + os.pathsep + os.environ["PATH"])
        require(SERVER.is_file() and AGENT.is_file(), "Build Release first")
        require(Path(shutil.which("codex", path=self.env["PATH"])).parent == tools, "Unsafe agent path")

    def use_adapter(self, script="delivery_agent.py"):
        tools = self.root / "bin"
        require(script in ("delivery_agent.py", "bug_agent.py", "planned_agent.py", "integration_agent.py", "depot_agent.py"),
                "Unknown test agent")
        files = {"factory.py", script}
        if script != "depot_agent.py":
            files.update(("delivery_agent.py", "bug_agent.py", "planned_agent.py"))
        for name in files:
            shutil.copyfile(Path(__file__).with_name(name), tools / name)
        self.env["KUGG_FIXTURE_PYTHON"] = sys.executable
        if os.name == "nt":
            (tools / "codex.cmd").write_text(f'@echo off\n"%KUGG_FIXTURE_PYTHON%" -B "%~dp0{script}" %*\n')
        else:
            (tools / "codex").write_text(f'#!/bin/sh\nexec "$KUGG_FIXTURE_PYTHON" -B "$(dirname "$0")/{script}" "$@"\n')

    @contextmanager
    def server(self):
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        self.url = f"http://localhost:{port}"
        with self.log.open("ab") as output:
            offset = output.tell()
            proc = subprocess.Popen(["dotnet", str(SERVER), "--parent", str(os.getpid()), "--port", str(port)],
                                    cwd=self.root, env=self.env, stdout=output, stderr=subprocess.STDOUT,
                                    start_new_session=True)
            try:
                deadline = time.monotonic() + 30
                with self.log.open("rb") as stream:
                    stream.seek(offset)
                    message = b""
                    while f"Kugg on {self.url}/".encode() not in message:
                        require(proc.poll() is None and time.monotonic() < deadline, "Kugg failed to start")
                        message += stream.read()
                        time.sleep(.05)
                self.proc = proc
                yield
            finally:
                if proc.poll() is None:
                    proc.terminate()
                    try:
                        proc.wait(10)
                    except subprocess.TimeoutExpired:
                        proc.kill()
                        proc.wait()

    def request(self, path, body=None, allowed=(200,)):
        headers = {"Origin": self.url, "X-Kugg-Dashboard": "workspace", "Content-Type": "application/json"}
        req = Request(self.url + "/api/" + path, json.dumps(body).encode() if body else None, headers)
        try:
            response = build_opener(ProxyHandler({})).open(req, timeout=35)
        except HTTPError as exc:
            response = exc
        with response:
            text = response.read().decode()
            require(response.status in allowed, (path, response.status, text[:400]))
            return response.status, text

    def boards(self):
        boards = json.loads(self.request("boards")[1])["repos"]
        for board in boards:
            require(not board.get("configurationError"), board.get("configurationError"))
            for entry in board["jobs"]:
                job = entry["job"]
                if job["stage"] != "needs-human":
                    continue
                waiting = [col["name"] for col in board["columns"] if "needs-human" in col["states"]]
                lane = waiting[0] if waiting else job["workflow"].get("questionColumn")
                expected = "Approve" if job["workflow"].get("pausedAt") == "present" else "Needs you"
                require(lane == expected and any(c["name"] == lane for c in board["columns"]),
                        ("wrong question column", job["id"], lane, expected))
        return boards

    def attach(self, repo):
        self.request("workspaces/repository", dict(workspace=SPACE, path=str(repo)))
        entry = next(b for b in self.boards() if b["id"] == ENTRY)
        require(any(r["identity"] == str(repo) for r in entry["repositories"]), ("missing link", repo))
        return str(repo)

    def start(self, item):
        index, identity = item
        title = f"Fast UX enterprise greeting {index}"
        return self.request("workspace/run", dict(workspace=ENTRY, request=title, repository=identity,
                                                  tool="codex", auto=True), (202,))[1]

    def answer(self, job, answer, *, space=SPACE, allowed=(202, 409), **options):
        workspace = space + "/" + board_of(job)
        return self.request("workspace/answer", dict(workspace=workspace, job=job["id"],
                            visit=job["workflow"]["visit"], answer=answer, **options), allowed)

    def paused(self, expected, step, previous=None):
        deadline = time.monotonic() + 150
        while True:
            jobs = {}
            for board in self.boards():
                for entry in board["jobs"]:
                    job = entry["job"]
                    key = job["id"].removesuffix("~orchestrator")
                    require(board["workspaceId"] == board_of(job), ("wrong board", key))
                    require(key in expected and key not in jobs, ("stray or duplicate card", key))
                    require(job["repo"] == expected[key], ("wrong repo", key, job["repo"], expected[key]))
                    require(job["stage"] not in ("failed", "merged", "done", "stopped", "rejected"),
                            (key, job["stage"], job.get("note"), job.get("steps", [])[-1:]))
                    require(not any(s["step"] in ("builder", "merge") for s in job["steps"]), ("early delivery", key))
                    jobs[key] = job
            if len(jobs) == len(expected) and all(j["stage"] == "needs-human" and
                    j["workflow"].get("pausedAt") == step and (not previous or
                    j["workflow"]["visit"] > previous[k]["workflow"]["visit"]) for k, j in jobs.items()):
                return jobs
            require(time.monotonic() < deadline, ("missing pause", step,
                    {k: (j["stage"], j["workflow"], j.get("note")) for k, j in jobs.items()}))
            time.sleep(.2)


def race_answers(factory, jobs):
    # Two tabs submit the same visit at once. Neither is allowed to answer a later question.
    pairs = [(job, threading.Barrier(2)) for job in jobs.values()]

    def send(pair):
        job, barrier = pair
        barrier.wait(15)
        return factory.answer(job, "Add a greeting screen.")

    responses = parallel(pairs + pairs, send)
    for i, key in enumerate(jobs):
        replies = [responses[i], responses[i + len(pairs)]]
        require(sorted(status for status, _ in replies) == [202, 409], (key, replies))


def exercise(log, count, rng, record):
    with tempfile.TemporaryDirectory(prefix="kugg-stability-") as directory:
        root = Path(directory).resolve()
        repos = [repository(root, f"Sample {i}") for i in range(3)]
        heads = [git(repo, "rev-parse", "HEAD") for repo in repos]
        f = Factory(root, log)
        with f.server():
            identities = [f.attach(repo) for repo in repos]
            targets = [identities[i % len(repos)] for i in range(count)]
            rng.shuffle(targets)
            ids = parallel(list(enumerate(targets)), f.start)
            require(len(set(ids)) == count, ("duplicate ID", ids))
            expected = dict(zip(ids, targets))
            first = f.paused(expected, "triage")
            require(all("visible screen" in j["note"] for j in first.values()), "Missing question")
            record("questions", cards=ids, repos=len(repos), targets=[Path(t).name for t in targets])
            # Hard process loss after a visible question, without a graceful shutdown.
            f.proc.kill()
            f.proc.wait(10)
        with f.server():
            recovered = f.paused(expected, "triage")
            for key, job in first.items():
                for field in ("workflow", "note", "steps"):
                    require(recovered[key][field] == job[field], ("restart changed", key, field))
            race_answers(f, first)
            design = f.paused(expected, "present", first)
            for key, job in design.items():
                require(job["workflow"]["questionColumn"] == "Approve", ("wrong approval", key))
                require(f.answer(first[key], "Obsolete answer")[0] == 409, ("stale answer", key))
                require([s["step"] for s in job["steps"]].count("designer") == 1, ("duplicate", key))
            record("approval", accepted=count, rejected=count * 2)
            parallel(list(design.values()), lambda j: require(f.answer(j, "Use a full stop.", rework=True)[0] == 202, j["id"]))
            revised = f.paused(expected, "present", design)
            for key, job in revised.items():
                require("revised.png" in job["note"], ("missing feedback", key))
                require([s["step"] for s in job["steps"]].count("designer") == 2, ("lost revision", key))
            record("feedback", revisions=count)
        for repo, head in zip(repos, heads):
            require(git(repo, "rev-parse", "HEAD") == head and not git(repo, "status", "--porcelain"),
                    ("unapproved changes", repo))


def delivery(log, record):
    """Three real repositories. One target moves, one policy blocks, one can merge."""
    with tempfile.TemporaryDirectory(prefix="kugg-delivery-") as directory:
        root = Path(directory).resolve()
        repos = {case: repository(root, case) for case in ("pairA", "blocked", "conflict")}
        repos["pairB"] = repos["pairA"]
        heads = {case: git(repo, "rev-parse", "HEAD") for case, repo in repos.items()}
        f = Factory(root, log)
        f.use_adapter()
        with f.server():
            for repo in dict.fromkeys(repos.values()):
                f.attach(repo)

            def start(case):
                return f.request("workspace/run", dict(workspace=ENTRY, request="Fast REST enterprise greeting " + case,
                                 repository=str(repos[case]), tool="codex", auto=True), (202,))[1]

            ids = dict(zip(repos, parallel(list(repos), start)))
            record("delivery-start", cards=ids)
            deadline = time.monotonic() + 180
            while True:
                entries = [e for b in f.boards() for e in b["jobs"]]
                jobs = {e["job"]["id"].removesuffix("~orchestrator"): e["job"] for e in entries}
                require(len(jobs) == len(entries), "Duplicate card on handoff")
                for job in jobs.values():
                    require(job["stage"] not in ("failed", "stopped", "rejected"),
                            (job["id"], job["stage"], job.get("note"), job["steps"][-1:]))
                if len(jobs) == len(repos) and all(not e["live"] and e["job"]["stage"] in ("merged", "needs-human") for e in entries):
                    break
                require(time.monotonic() < deadline, ("delivery timeout", [(k, j["stage"]) for k, j in jobs.items()]))
                time.sleep(.25)
            winners = [k for k in ("pairA", "pairB") if jobs[ids[k]]["stage"] == "merged"]
            require(len(winners) == 1, ("expected exactly one integrated sibling", winners))
            for case, repo in repos.items():
                job = jobs[ids[case]]
                require(job["repo"] == str(repo) and board_of(job) == "dark-factory", ("wrong route", case))
                require("ux-factory" not in job["boardVersions"], "REST entered UX")
                require(not git(repo, "status", "--porcelain"), ("dirty target", case))
                head = git(repo, "rev-parse", "main")
                source, target = (root / (case + ".review")).read_text().split()
                sibling_lost = case.startswith("pair") and case not in winners
                require(target == (head if sibling_lost else heads[case]), "wrong target at review")
                if case in winners:
                    require(job["stage"] == "merged" and job["mergeCommit"] == head, ("false merge", case))
                    require(git(repo, "rev-parse", "main^1") == heads[case] and
                            git(repo, "rev-parse", "main^2") == source, "wrong parents")
                else:
                    require(git(repo, "rev-parse", job["branch"]) == source, "changed pending branch")
                    paused_at = "merge" if case == "blocked" else "resolve"
                    require(job["stage"] == "needs-human" and job["workflow"]["pausedAt"] == paused_at
                            and not job.get("mergeCommit") and not job.get("ended"), ("unsafe stop", case))
                    require("?" in job["note"], ("no decision requested", case, job["note"]))
                    if case == "conflict":
                        require(git(repo, "rev-parse", "main^") == heads[case] and
                                git(repo, "show", "main:greeting.txt") == "Goodbye", "lost external update")
                    elif case == "blocked":
                        require(head == heads[case], "blocked branch changed")
                record("delivery", case=case, stage=job["stage"], commit=head, note=job.get("note"),
                       remotes=git(repo, "remote").splitlines())
            # Use the actual route menu emitted for the scripted dispatcher in this build.
            prompt = next(f.home.rglob("dispatcher.prompt.txt")).read_text(encoding="utf-8")
            menu = prompt.split("Choose exactly one outcome and write only its ID in ", 1)[1]
            menu = menu.split(".outcome:\n", 1)[1].split("If you cannot go on", 1)[0].strip()
            outcomes = {line.partition(":")[0] for line in menu.splitlines()}
            require(outcomes == {"BUG", "ISSUE", "TEXT_EDIT", "STORY", "TASK", "UX"}, "Unexpected route menu")
            return menu
