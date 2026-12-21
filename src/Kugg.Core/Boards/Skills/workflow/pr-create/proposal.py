"""Inspect a card's committed changes against the runner's target. No network or writes."""
import json
import os
import subprocess
import sys


def git(*args):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(
        ["git", "--no-replace-objects", "--no-optional-locks", "-c", "core.fsmonitor=false", *args],
        cwd=os.environ["KUGG_WORKTREE"], env=env, stderr=subprocess.DEVNULL, timeout=30
    ).rstrip(b"\n")


def inspect():
    base, branch = os.environ["KUGG_BASE"], os.environ["KUGG_BRANCH"]
    if not base and not branch:
        return dict(state="unassigned")
    if not base or not branch or base == branch:
        raise ValueError()
    git("check-ref-format", "refs/heads/" + base)
    if not os.path.samefile(os.environ["KUGG_WORKTREE"], os.fsdecode(git("rev-parse", "--show-toplevel"))):
        raise ValueError()
    if git("symbolic-ref", "HEAD") != os.fsencode("refs/heads/" + branch):
        raise ValueError()
    if git("status", "--porcelain=v1", "--untracked-files=normal", "--ignore-submodules=none", "-z"):
        return dict(state="dirty")
    remotes = git("remote").splitlines()
    if remotes and b"origin" not in remotes:
        raise ValueError()
    ref = ("refs/remotes/origin/" if remotes else "refs/heads/") + base
    target = git("rev-parse", "--verify", ref + "^{commit}").decode("ascii")
    head = git("rev-parse", "--verify", "HEAD").decode("ascii")
    start, = git("merge-base", "--all", target, head).decode("ascii").splitlines()
    tree = git("rev-parse", head + "^{tree}")
    state = "hosted" if remotes else "local"
    if tree in (git("rev-parse", start + "^{tree}"), git("rev-parse", target + "^{tree}")):
        state = "unchanged"
    if git("rev-parse", "--verify", "HEAD").decode("ascii") != head:
        raise ValueError()
    return dict(state=state, target=target, head=head)


if __name__ == "__main__":
    try:
        print(json.dumps(inspect()))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError):
        sys.exit("Cannot verify the card branch and target. Check the repository before publishing.")
