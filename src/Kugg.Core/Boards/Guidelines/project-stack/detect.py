"""List toolchain hints in a pinned Git tree. Never import, install or run project code."""
import argparse
from collections import defaultdict
import json
import os
from pathlib import PurePosixPath
import subprocess
import sys

MARKERS = {
    "dotnet": {"Directory.Build.props", "Directory.Packages.props"},
    "javascript": {"package.json", "tsconfig.json", "pnpm-workspace.yaml", "deno.json", "deno.jsonc"},
    "python": {"pyproject.toml", "setup.cfg", "setup.py", "requirements.txt", "Pipfile", "tox.ini", "pytest.ini"},
    "jvm": {"pom.xml", "build.gradle", "build.gradle.kts", "settings.gradle", "settings.gradle.kts"},
    "go": {"go.mod", "go.work"},
    "rust": {"Cargo.toml"},
}
LOCKS = {"package-lock.json", "npm-shrinkwrap.json", "pnpm-lock.yaml", "yarn.lock", "bun.lock",
         "bun.lockb", "uv.lock", "poetry.lock", "Pipfile.lock", "Cargo.lock", "go.sum", "packages.lock.json"}
SUFFIX = {".csproj", ".fsproj", ".vbproj", ".sln", ".slnx"}
SOURCE = {"dotnet": "cs fs vb razor", "javascript": "js cjs mjs jsx ts mts cts tsx vue svelte",
          "python": "py pyi", "jvm": "java kt kts", "go": "go", "rust": "rs"}
BY_EXT = {"." + ext: key for key, values in SOURCE.items() for ext in values.split()}
SKIP = {".git", "node_modules", ".venv", "venv", "vendor", "target", "obj", "__pycache__", "dist"}
TOOLS = {"build", "check", "test", "test:unit", "test:integration", "lint", "typecheck", "smoke"}


def git(*args):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(["git", "--no-replace-objects", *args], stderr=subprocess.DEVNULL,
                                   timeout=30, env=env)


def package(blob):
    # Only return known names. Even a repository's test command is untrusted input.
    if int(git("cat-file", "-s", blob)) > 262144:
        return ["oversize"]
    try:
        obj = json.loads(git("cat-file", "blob", blob))
        scripts = obj.get("scripts", {})
        if not isinstance(scripts, dict):
            return ["invalid"]
        return sorted(TOOLS.intersection(scripts))
    except (ValueError, AttributeError, RecursionError):
        return ["invalid"]


def profile(head, paths):
    roots = defaultdict(list)
    locks, sources, skipped = [], defaultdict(set), 0
    for entry in git("ls-tree", "-rz", "--full-tree", head).split(b"\0"):
        if not entry:
            continue
        meta, raw = entry.split(b"\t", 1)
        mode, _, oid = meta.split()
        path = PurePosixPath(raw.decode("utf-8"))
        if not mode.startswith(b"100") or SKIP.intersection(path.parts[:-1]):
            skipped += 1
            continue
        suffix = path.suffix.lower()
        if path.name in LOCKS:
            locks.append((path, oid))
        key = "dotnet" if suffix in SUFFIX else next((k for k, names in MARKERS.items() if path.name in names), None)
        if key:
            roots[key].append((path, oid))
        elif suffix in BY_EXT:
            sources[BY_EXT[suffix]].add(suffix)

    def priority(item):
        path = item[0]
        relevant = any(path.parent in p.parents for p in paths)
        return (not relevant, -len(path.parts) if relevant else len(path.parts), str(path))

    result = {}
    for key in sorted(roots.keys() | sources.keys()):
        projects = sorted(roots[key], key=priority)
        item = {"manifests": [str(p) for p, _ in projects[:8]], "source": sorted(sources[key])}
        if len(projects) > 8:
            item["more"] = len(projects)-8
        if key == "javascript":
            item["scripts"] = {str(p): package(oid) for p, oid in projects[:8] if p.name == "package.json"}
        result[key] = item
    nearby = [str(p) for p, _ in sorted(locks, key=priority)[:12]]
    return dict(head=head, stacks=result, locks=nearby, moreLocks=max(0, len(locks)-12), excluded=skipped)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--path", action="append", default=[], help="Prioritize a repository-relative path")
    args = parser.parse_args()
    head = git("rev-parse", "--verify", "HEAD^{commit}").decode().strip()
    report = profile(head, [PurePosixPath(p) for p in args.path])
    if git("rev-parse", "--verify", "HEAD").decode().strip() != head:
        raise ValueError("HEAD moved")
    print(json.dumps(report, separators=(",", ":")))


if __name__ == "__main__":
    try:
        main()
    except (OSError, ValueError, subprocess.SubprocessError):
        sys.exit("Project hints unavailable. Inspect manifests and CI manually.")
