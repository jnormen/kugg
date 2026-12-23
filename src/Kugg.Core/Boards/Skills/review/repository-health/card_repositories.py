"""The repositories one job changed. Every one needs its own review before the step has an outcome."""
from hashlib import sha256
import json
import os
import re

STOPS = "Problems that stop this change · "


def listed():
    return json.loads(os.environ.get("KUGG_REPOSITORIES") or "[]")


def assigned():
    items = listed()
    return items if len(items) > 1 else []


def here(git, items):
    top = git("rev-parse", "--show-toplevel").decode().strip()
    for index, item in enumerate(items):
        if os.path.samefile(item["worktree"], top):
            return index
    raise ValueError("Run from the worktree of one of the job's repositories")


def history_name(git):
    """Each repository has open findings of its own. The first keeps the name used by jobs with one."""
    items = assigned()
    index = here(git, items) if items else 0
    suffix = "-" + sha256(items[index]["repository"].encode()).hexdigest()[:12] if index else ""
    return f"review-history{suffix}.json"


def base_commit(git):
    """Where the job left its base branch in the repository under review."""
    items = listed()
    if not items:
        raise ValueError("No base revision to compare with. Leave out before, so the finding counts as new")
    item = items[here(git, items)]
    return start_of(git, item, "HEAD")


def start_of(git, item, head):
    def there(*args):
        return git("-C", item["worktree"], *args).decode().strip()

    remote = "refs/remotes/origin/" + item["base"]
    base = remote if there("for-each-ref", remote) else "refs/heads/" + item["base"]
    return there("merge-base", base, head)


def changed_head(git, item):
    """The commit to review, or None when the job left this repository as it was."""
    def there(*args):
        return git("-C", item["worktree"], *args).decode().strip()

    head = there("rev-parse", "--verify", "HEAD")
    start = start_of(git, item, head)
    return None if there("rev-parse", start + "^{tree}") == there("rev-parse", head + "^{tree}") else head


def combine(git, path, body, perfect):
    """Put this review beside the job's other current ones. Returns the text, the result and what is still missing."""
    items = assigned()
    if not items:
        return body, perfect, []
    current = here(git, items)
    earlier = sections(path.read_text(encoding="utf-8") if path.exists() else "", items)
    parts, missing = [], []
    for index, item in enumerate(items):
        name, head = item["repository"], changed_head(git, item)
        if index == current:
            part = body
        else:
            part = earlier.get(name, "")
            if f"\nReviewed commit: {head}\n" not in part:
                if head:
                    missing.append(f"{name} in {item['worktree']}")
                continue
            perfect = perfect and f"\n{STOPS}0\n" in part
        parts.append(f"# Repository {name}\n\n{part.strip()}\n")
    return "\n".join(parts), perfect, missing


def sections(text, items):
    names = "|".join(re.escape(item["repository"]) for item in items)
    pieces = re.split(rf"^# Repository ({names})$", text, flags=re.MULTILINE)
    return dict(zip(pieces[1::2], pieces[2::2]))
