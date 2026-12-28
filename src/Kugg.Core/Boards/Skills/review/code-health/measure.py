"""Compare committed source trees without checking out or running their code (Python 3.9+)."""
import argparse
from collections import defaultdict
from fnmatch import fnmatchcase
import hashlib
import json
import os
import posixpath
import subprocess
import xml.etree.ElementTree as ET

SOURCE = {".cs", ".fs", ".vb", ".js", ".jsx", ".ts", ".tsx", ".py", ".rb", ".java",
          ".kt", ".go", ".rs", ".php", ".c", ".h", ".cpp", ".swift", ".scala"}
PROJECT = {".csproj", ".fsproj", ".vbproj"}
RULES = ".kugg-boundaries.json"


def git(*args, data=None):
    keys = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME")
    env = {key: os.environ[key] for key in keys if key in os.environ}
    env.update(GIT_TERMINAL_PROMPT="0", GIT_NO_LAZY_FETCH="1")
    return subprocess.check_output(["git", "--no-replace-objects", *args], env=env, input=data)


def snapshot(revision):
    files, sizes = {}, {}
    for entry in git("ls-tree", "-rlz", revision).split(b"\0"):
        if not entry:
            continue
        meta, raw_path = entry.split(b"\t", 1)
        mode, _, oid, size = meta.split()
        path = raw_path.decode()
        suffix = posixpath.splitext(path)[1].lower()
        if mode.startswith(b"100") and (suffix in SOURCE | PROJECT or path == RULES):
            files[path] = oid
            sizes[oid] = int(size)
    if sum(sizes.values()) > 64 * 1024**2 or len(files) > 20000:
        raise ValueError("Source scan budget exceeded")
    data = git("cat-file", "--batch", data=b"".join(k+b"\n" for k in sizes))
    contents, offset = {}, 0
    for oid, size in sizes.items():
        end = data.index(b"\n", offset)
        if data[offset:end].split() != [oid, b"blob", str(size).encode()]:
            raise ValueError("Unexpected Git object")
        contents[oid] = data[end+1:end+1+size].decode("utf-8-sig")
        offset = end + size + 2
    return {path: contents[oid] for path, oid in files.items()}


def project_edges(files, projects):
    edges = set()
    for path in projects:
        xml = files[path]
        if "<!DOCTYPE" in xml:
            raise ValueError("Unsupported project DTD")
        for ref in ET.fromstring(xml).iter():
            if ref.tag.split("}")[-1] != "ProjectReference" or "Include" not in ref.attrib:
                continue
            target = posixpath.normpath(posixpath.join(posixpath.dirname(path), ref.attrib["Include"].replace("\\", "/")))
            if target not in projects:
                raise ValueError(f"Unresolved reference in {path} to {target}")
            edges.add((path, target))
    return edges


def cyclic_projects(projects, outgoing):
    cyclic = set()
    for start in projects:
        pending, visited = list(outgoing[start]), set()
        while pending:
            node = pending.pop()
            if node == start:
                cyclic.add(start)
                break
            if node not in visited:
                visited.add(node)
                pending.extend(outgoing[node] - visited)
    return cyclic


def architecture(files, rules, missing):
    projects = {p for p in files if posixpath.splitext(p)[1].lower() in PROJECT}
    try:
        if not projects:
            raise ValueError("No .NET projects")
        edges = project_edges(files, projects)
    except (ValueError, ET.ParseError) as error:
        missing["architecture"] = str(error)
        return {}, {}
    outgoing, incoming = defaultdict(set), defaultdict(set)
    for source, target in edges:
        outgoing[source].add(target)
        incoming[target].add(source)
    cyclic = cyclic_projects(projects, outgoing)
    counts = dict(projects=len(projects), cycles=len(cyclic),
                  fanin=max(len(incoming[p]) for p in projects), fanout=max(len(outgoing[p]) for p in projects))
    findings = {"cycles": cyclic}
    if rules:
        blocked = {(a, b) for a, b in edges for source, target in rules
                   if fnmatchcase(a, source) and fnmatchcase(b, target)}
        counts["boundaries"] = len(blocked)
        findings["boundaries"] = blocked
    else:
        missing["boundaries"] = "No baseline boundary rules"
    return counts, findings


def measure(files, rules):
    windows, missing = defaultdict(list), {}
    counts, findings = architecture(files, rules, missing)
    lines = comments = sources = 0
    for path, text in files.items():
        ext = posixpath.splitext(path)[1].lower()
        if ext not in SOURCE:
            continue
        sources += 1
        prefix = {"py": "#", "rb": "#", "vb": "'", "h": "//"}.get(ext[1:], "//")
        code = []
        for number, line in enumerate(text.splitlines(), 1):
            lines += 1
            line = line.strip()
            if line.startswith(prefix):
                comments += 1
            elif len(line) >= 5:
                code.append((number, line))
        for i in range(len(code)-5):
            block = "\n".join(line for _, line in code[i:i+6])
            key = hashlib.sha256(block.encode()).hexdigest()
            windows[key].append((path, code[i][0]))
    if sources:
        repeats = {k: v for k, v in windows.items() if len(v) > 1}
        counts.update(lines=lines, comments=comments, duplicates=sum(len(v)-1 for v in repeats.values()))
        findings["duplicates"] = repeats
    else:
        missing["source"] = "No supported source files"
    return counts, findings, missing


def new_repeat_locations(previous, current):
    for key, locations in current.items():
        old = previous.get(key, [])
        if len(locations) > len(old):
            known = set(old)
            yield [entry for entry in locations if entry not in known]


def compare(base, head):
    before, after = snapshot(base), snapshot(head)
    rules = json.loads(before.get(RULES, "[]"))
    if not isinstance(rules, list) or not all(isinstance(pair, list) and len(pair) == 2 and
            all(isinstance(item, str) and item for item in pair) for pair in rules):
        raise ValueError(f"Expected pairs of forbidden project path patterns in {RULES}")
    old, prior, left = measure(before, rules)
    new, current, right = measure(after, rules)
    added = {k: sorted(v - prior[k]) for k, v in current.items() if k != "duplicates" and k in prior}
    if "duplicates" in prior and "duplicates" in current:
        added["duplicates"] = list(new_repeat_locations(prior["duplicates"], current["duplicates"]))
    print(json.dumps(dict(before=old, after=new, newFindings=added, missing=[left, right],
                          rulesChanged=before.get(RULES) != after.get(RULES)), indent=2))
    names = "lines comments duplicates projects cycles boundaries fanin fanout".split()
    print("Comparison:", base, head, *(f"{k}={old.get(k,'?')}/{new.get(k,'?')}" for k in names))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("base")
    args = parser.parse_args()
    tip = git("rev-parse", "--verify", "HEAD").decode().strip()
    # The runner fetches the base from origin and leaves a local branch of that name as it was.
    targets = git("for-each-ref", "--format=%(objectname)", "refs/remotes/origin/" + args.base,
                  "refs/heads/" + args.base).decode().split()
    targets = targets or [git("rev-parse", "--verify", "--end-of-options", args.base + "^{commit}").decode().strip()]
    compare(git("merge-base", tip, *targets).decode().strip(), tip)
