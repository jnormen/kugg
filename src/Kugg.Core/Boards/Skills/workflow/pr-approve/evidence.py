"""Index revision claims from explicit member receipts. Never infer the required workflow or approve it."""
import json
import os
from pathlib import Path
import re
import subprocess
import sys

LABEL = re.compile(r"^\s*[-*]?\s*(?:Tested|Verified|Measured|Reviewed) commit\s*:", re.I)
REVISION = re.compile(r"(`?)([0-9a-f]{40}(?:[0-9a-f]{24})?)\1")
ID = re.compile(r"[a-zA-Z][a-zA-Z0-9_-]*")


def head():
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(["git", "--no-replace-objects", "rev-parse", "--verify", "HEAD^{commit}"],
                                   env=env, stderr=subprocess.DEVNULL, timeout=15).decode().strip()


def inspect(folder, ref, expected):
    visit, member = ref.split("/", 1)
    if not re.fullmatch(r"visit-[1-9][0-9]*", visit) or not ID.fullmatch(member):
        raise ValueError()
    path = folder / visit / (member + ".receipt.json")
    if path.resolve() != path or not path.is_file() or path.stat().st_size > 1024**2:
        return "missing"
    receipt = json.loads(path.read_text(encoding="utf-8-sig"))
    if not isinstance(receipt, dict) or receipt.get("Id") != member or not isinstance(receipt.get("Text"), str):
        return "invalid"
    result = receipt.get("Outcome")
    if not isinstance(result, str) or not ID.fullmatch(result):
        return "invalid"
    claims = [line.partition(":")[2].strip() for line in receipt["Text"].splitlines() if LABEL.match(line)]
    claim = REVISION.fullmatch(claims[0]) if len(claims) == 1 else None
    if not claim:
        return "absent or ambiguous"
    return dict(outcome=result, revision=claim[2], matches=claim[2] == expected)


if __name__ == "__main__":
    try:
        refs = sys.argv[1:]
        if not refs or len(refs) > 64 or len(set(refs)) != len(refs):
            raise ValueError()
        root = Path(os.environ["KUGG_JOB_DIR"]).resolve(strict=True)
        pinned = head()
        rows = {ref: inspect(root, ref, pinned) for ref in refs}
        if head() != pinned:
            raise ValueError()
        print(json.dumps(dict(head=pinned, claims=rows), separators=(",", ":")))
    except (ValueError, KeyError, OSError, RuntimeError, subprocess.SubprocessError):
        sys.exit("Evidence index unavailable. Recheck the revision and original reports.")
