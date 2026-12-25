"""Compare prior findings without carrying approvals into a new review."""
from hashlib import sha256
from importlib.metadata import PackageNotFoundError, version
import json
import os
from pathlib import Path
import sys
import tempfile

import card_repositories


def digest(value):
    return sha256(json.dumps(value, sort_keys=True, separators=(",", ":")).encode()).hexdigest()


def tools():
    folder = Path(__file__).resolve().parent
    versions = {"python": sys.version}
    for line in (folder / "requirements.txt").read_text().splitlines():
        name = line.partition("==")[0]
        try:
            versions[name] = version(name)
        except PackageNotFoundError:
            versions[name] = None
    for name in ("score.py", "health_signals.py", "cohesion.py", "review_plan.py", "card_repositories.py", "checks.md", "SKILL.md"):
        versions[name] = sha256((folder / name).read_bytes()).hexdigest()
    return versions


def cache_file(git, card_dir):
    base = os.getenv("KUGG_REVIEW_CACHE")
    if base == "off":
        return None
    checkout = Path(git("rev-parse", "--show-toplevel").decode().strip()).resolve()
    if card_dir is not None:
        path = card_dir / card_repositories.history_name(git)
        if (not card_dir.is_absolute() or not card_dir.is_dir() or path.is_symlink()
                or path.resolve().is_relative_to(checkout)):
            raise ValueError("Use the existing absolute card directory outside the checkout")
        return path
    folder = Path(base) if base else Path.home() / ".cache" / "kugg" / "review"
    if not folder.is_absolute() or folder.resolve().is_relative_to(checkout):
        raise ValueError("Choose an absolute review cache outside the checkout or set KUGG_REVIEW_CACHE=off")
    common = git("rev-parse", "--path-format=absolute", "--git-common-dir").decode().strip()
    return folder / (digest(os.path.normcase(os.path.realpath(common))) + ".json")


def load(path, *, required_if_present=False):
    if path:
        try:
            record = json.loads(path.read_bytes())
            if digest(record["state"]) == record["checksum"]:
                return record["state"]
            raise ValueError("History checksum mismatch")
        except FileNotFoundError:
            return {}
        except (OSError, ValueError, TypeError, KeyError, RecursionError) as error:
            if required_if_present:
                raise ValueError("Cannot verify the card's review history") from error
    return {}


def save(path, state):
    path.parent.mkdir(parents=True, exist_ok=True, mode=0o700)
    data = json.dumps(dict(state=state, checksum=digest(state))).encode()
    handle = tempfile.NamedTemporaryFile(dir=path.parent, delete=False)
    temp = Path(handle.name)
    try:
        with handle:
            handle.write(data)
        temp.replace(path)
    finally:
        temp.unlink(missing_ok=True)


class Plan:
    def __init__(self, git, review, groups, card_dir=None):
        self.path = cache_file(git, card_dir)
        self.on_card = card_dir is not None
        self.old = load(self.path, required_if_present=self.on_card)
        self.groups = groups
        self.commit = review["commit"]
        context = review.get("context", "")
        if not isinstance(context, str):
            raise ValueError("Expected external review context")
        # Bind the planning and scoring processes to the same frozen assignment.
        if os.getenv("KUGG_REVIEW_CONTEXT"):
            context = [os.environ["KUGG_REVIEW_CONTEXT"], context]
        versions = tools()
        self.analyzers = {name: v for name, v in versions.items() if not name.endswith((".md", ".py"))}
        self.key = digest([self.commit, groups, context, versions, self.old, self.on_card])
        self.prior = {str(i): dict(item, path=self.old["paths"][str(item["file"])])
                      for i, item in enumerate(self.old.get("findings", []), 1)}

    def describe(self, details):
        return dict(commit=self.commit, plan=self.key, baseline=self.old.get("commit"), analyzers=self.analyzers,
                    read=sorted(self.groups), reuse=[], details=details, prior=self.prior)

    def verify(self, review, files, text):
        if review.get("plan") != self.key:
            raise ValueError("Review plan missing or changed. Plan again")
        findings = review["findings"]
        current = {(files[r["file"]][0], r["kind"], r["line"]) for r in findings}
        notes = []
        for index, risk in self.prior.items():
            path = risk["path"]
            if (path, risk["kind"], risk["line"]) in current:
                continue
            if index not in review.get("resolutions", {}):
                raise ValueError(f"Recheck prior finding {index} at {path} and document its disposition")
            notes.append(f"- Prior {index} · {path} · {risk['kind']} · {text(review['resolutions'][index])}")
        self.state = dict(commit=self.commit, findings=findings,
                          paths={str(r["file"]): files[r["file"]][0] for r in findings})
        baseline = self.old.get("commit", "none")
        summary = f"Read {len(self.groups)} · baseline {baseline}"
        return "\n## Review plan\n" + "\n".join([summary, *notes]) + "\n"

    def publish(self):
        if not self.path:
            return
        if self.old != load(self.path, required_if_present=self.on_card):
            raise ValueError("Concurrent review updated the baseline. Plan again")
        save(self.path, self.state)
