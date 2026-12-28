"""Identify the committed diff before and after checks. Never run project commands."""
import json
import os
import re
import subprocess
import sys


def git(*args):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(
        ["git", "--no-replace-objects", "--no-optional-locks", "-c", "core.fsmonitor=false", *args],
        cwd=os.environ["KUGG_WORKTREE"], env=env,
        stderr=subprocess.DEVNULL, timeout=30)


def oid(*args):
    value = git(*args).decode("ascii").strip()
    if not re.fullmatch(r"[a-f0-9]{40}(?:[a-f0-9]{24})?", value):
        raise ValueError()
    return value


def branch_point(base, head):
    """Where head left base. The runner fetches base from origin and leaves a local branch as it was."""
    refs = git("for-each-ref", "--format=%(objectname)", "refs/remotes/origin/" + base, "refs/heads/" + base)
    tips = refs.decode("ascii").split() or [oid("rev-parse", "--verify", "--end-of-options", base + "^{commit}")]
    start = oid("merge-base", "--all", head, *tips)
    return next((tip for tip in tips if oid("merge-base", "--all", head, tip) == start), tips[0]), start


def inspect(expected=None):
    root = os.environ["KUGG_WORKTREE"]
    if not os.path.samefile(root, os.fsdecode(git("rev-parse", "--show-toplevel").rstrip(b"\n"))):
        raise ValueError()
    head = oid("rev-parse", "--verify", "HEAD")
    if expected is not None and head != expected:
        sys.exit("HEAD differs from the tested revision.")
    base = os.environ["KUGG_BASE"]
    if not base:
        raise ValueError()
    base, start = branch_point(base, head)
    diff = ("diff", "--no-ext-diff", "--no-textconv", "--no-renames", "--ignore-submodules=none")
    paths = git(*diff, "--name-only", "-z", start, head, "--").decode("utf-8").split("\0")[:-1]
    try:
        git(*diff, "--check", start, head, "--")
        whitespace = True
    except subprocess.CalledProcessError as error:
        if error.returncode != 2:
            raise
        whitespace = False
    dirty = bool(git("status", "--porcelain=v1", "--untracked-files=normal", "--ignore-submodules=none", "-z"))
    if oid("rev-parse", "--verify", "HEAD") != head:
        sys.exit("HEAD changed during inspection.")
    return dict(head=head, base=base, mergeBase=start, dirty=dirty, diffCheck=whitespace,
                paths=paths[:32], more=max(0, len(paths) - 32))


if __name__ == "__main__":
    try:
        if len(sys.argv) > 2:
            raise ValueError()
        print(json.dumps(inspect(*sys.argv[1:]), separators=(",", ":")))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError):
        sys.exit("Could not verify the checkout and one merge base. Inspect Git directly.")
