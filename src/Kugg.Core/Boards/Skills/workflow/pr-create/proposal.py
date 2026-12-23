"""Inspect a card's committed changes against the runner's target. No network or writes."""
import json
import os
import subprocess
import sys


def git(*args, folder=None):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(
        ["git", "--no-replace-objects", "--no-optional-locks", "-c", "core.fsmonitor=false", *args],
        cwd=folder or os.environ["KUGG_WORKTREE"], env=env, stderr=subprocess.DEVNULL, timeout=30
    ).rstrip(b"\n")


def inspect(worktree, base, branch):
    def here(*args):
        return git(*args, folder=worktree)

    if not base and not branch:
        return dict(state="unassigned")
    if not base or not branch or base == branch:
        raise ValueError()
    here("check-ref-format", "refs/heads/" + base)
    if not os.path.samefile(worktree, os.fsdecode(here("rev-parse", "--show-toplevel"))):
        raise ValueError()
    if here("symbolic-ref", "HEAD") != os.fsencode("refs/heads/" + branch):
        raise ValueError()
    if here("status", "--porcelain=v1", "--untracked-files=normal", "--ignore-submodules=none", "-z"):
        return dict(state="dirty")
    remotes = here("remote").splitlines()
    if remotes and b"origin" not in remotes:
        raise ValueError()
    ref = ("refs/remotes/origin/" if remotes else "refs/heads/") + base
    target = here("rev-parse", "--verify", ref + "^{commit}").decode("ascii")
    head = here("rev-parse", "--verify", "HEAD").decode("ascii")
    start, = here("merge-base", "--all", target, head).decode("ascii").splitlines()
    tree = here("rev-parse", head + "^{tree}")
    state = "hosted" if remotes else "local"
    if tree in (here("rev-parse", start + "^{tree}"), here("rev-parse", target + "^{tree}")):
        state = "unchanged"
    if here("rev-parse", "--verify", "HEAD").decode("ascii") != head:
        raise ValueError()
    return dict(state=state, target=target, head=head)


if __name__ == "__main__":
    try:
        found = json.loads(os.environ.get("KUGG_REPOSITORIES") or "[]")
        if len(found) > 1:
            print(json.dumps(dict(repositories=[dict(repository=item["repository"], **inspect(item["worktree"], item["base"], item["branch"])) for item in found])))
        else:
            print(json.dumps(inspect(os.environ["KUGG_WORKTREE"], os.environ["KUGG_BASE"], os.environ["KUGG_BRANCH"])))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError):
        sys.exit("Cannot verify the card branch and target. Check the repository before publishing.")
