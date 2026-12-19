"""One read-only observation. Emit a digest only for a complete supported open PR snapshot."""
import hashlib
import json
import os
import re
import subprocess
import sys

# Smaller bounded reads are intentional. Large or partial reviews always need full agent inspection.
QUERY = """
query($owner:String!, $repo:String!, $number:Int!) {
  repository(owner:$owner, name:$repo) {
    pullRequest(number:$number) {
      id state isDraft baseRefName headRefName headRefOid reviewDecision
      reviewRequests(first:30) { pageInfo { hasNextPage } nodes { requestedReviewer { ... on User { id } ... on Team { id } } } }
      reviews(first:40) { pageInfo { hasNextPage } nodes { id state submittedAt updatedAt author { login } commit { oid } body } }
      comments(first:40) { pageInfo { hasNextPage } nodes { id updatedAt author { login } body } }
      reviewThreads(first:30) {
        pageInfo { hasNextPage }
        nodes { id isResolved isOutdated comments(first:20) {
          pageInfo { hasNextPage } nodes { id updatedAt author { login } body commit { oid } }
        } }
      }
    }
  }
}
"""


def read(command):
    common = ("PATH", "HOME", "USERPROFILE", "SYSTEMROOT", "TEMP", "TMP", "TMPDIR", "XDG_CONFIG_HOME",
              "APPDATA", "LOCALAPPDATA", "LANG", "LC_ALL", "HTTPS_PROXY", "https_proxy", "NO_PROXY", "no_proxy",
              "SSL_CERT_FILE", "SSL_CERT_DIR")
    if command[0] == "gh":
        keys = common + ("GH_TOKEN", "GITHUB_TOKEN", "GH_CONFIG_DIR")
        env = {"GH_PROMPT_DISABLED": "1"}
    elif command[0] == "az":
        keys = common + ("AZURE_CONFIG_DIR", "REQUESTS_CA_BUNDLE")
        env = {"AZURE_CORE_ONLY_SHOW_ERRORS": "true"}
    else:
        raise ValueError()
    env.update({key: os.environ[key] for key in keys if key in os.environ})
    raw = subprocess.check_output(command, timeout=15, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL,
                                  env=env)
    if len(raw) > 4 * 1024**2:
        raise ValueError()
    return json.loads(raw)


def records(nodes):
    return isinstance(nodes, list) and all(isinstance(item, dict) and item for item in nodes)


def page(connection):
    nodes = connection["nodes"]
    if connection["pageInfo"]["hasNextPage"] is not False or not records(nodes):
        raise ValueError()
    return nodes


def github(parts, number):
    owner, repo = parts
    data = read(["gh", "api", "--hostname", "github.com", "graphql", "-f", "query=" + QUERY,
                 "-f", "owner=" + owner, "-f", "repo=" + repo, "-F", "number=" + number])
    pr = data["data"]["repository"]["pullRequest"]
    if (data.get("errors") or pr["state"] != "OPEN" or not pr["headRefOid"] or pr["isDraft"] is not False
            or "reviewDecision" not in pr):
        raise ValueError()
    for field in ("reviews", "comments", "reviewRequests"):
        page(pr[field])
    for thread in page(pr["reviewThreads"]):
        page(thread["comments"])
    return pr


def azure(parts, number):
    org, project, _, repo = parts
    base = f"https://dev.azure.com/{org}/{project}/_apis/git/repositories/{repo}/pullrequests/{number}"

    def get(path):
        return read(["az", "rest", "--method", "get", "--resource", "499b84ac-1321-427f-aa17-267ca6975798",
                     "--url", base + path + "?api-version=7.1", "--output", "json"])

    pr = get("")
    if (str(pr["pullRequestId"]) != number or pr["status"] != "active" or pr.get("isDraft")
            or not pr["lastMergeSourceCommit"]["commitId"] or not records(pr["reviewers"])):
        raise ValueError()
    threads = get("/threads")
    if not records(threads["value"]) or threads["count"] != len(threads["value"]) or threads.get("continuationToken"):
        raise ValueError()
    return [pr, threads["value"]]


def observe(url):
    root, action, number = url.rsplit("/", 2)
    if root not in os.environ["KUGG_REVIEW_SCOPE"].split(",") or not re.fullmatch("[1-9][0-9]{0,8}", number):
        raise ValueError()
    scheme, empty, host, *parts = root.split("/")
    if scheme != "https:" or empty or not all(re.fullmatch("[a-zA-Z0-9_][a-zA-Z0-9_.-]*", p) for p in parts):
        raise ValueError()
    if host == "github.com" and len(parts) == 2 and action == "pull":
        state = github(parts, number)
    elif host == "dev.azure.com" and len(parts) == 4 and parts[2] == "_git" and action.lower() == "pullrequest":
        state = azure(parts, number)
    else:
        raise ValueError()
    encoded = json.dumps([url, state], sort_keys=True, separators=(",", ":"), allow_nan=False)
    return hashlib.sha256(encoded.encode()).hexdigest()


if __name__ == "__main__":
    try:
        key = sys.argv[1] if len(sys.argv) == 2 else os.environ["KUGG_OBSERVE_KEY"]
        print(observe(key))
    except (OSError, KeyError, TypeError, ValueError, RecursionError, subprocess.SubprocessError):
        sys.exit("Snapshot unavailable. Perform a full review check.")
