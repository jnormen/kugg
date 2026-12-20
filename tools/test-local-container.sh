#!/usr/bin/env bash
# Run with a published CLI and its server image already tagged locally.
set -euo pipefail
cli=${1:?Pass the path to the kugg executable}
export KUGG_FACTORY_HOME
KUGG_FACTORY_HOME=$(mktemp -d)
port=59716
url="http://127.0.0.1:$port"
instance() { env -u KUGG_LOCAL_KEY python3 -I "$(dirname "$0")/local-instance.py" "$port"; }
session() { instance | jq -er '.localSession | gsub("-"; "")'; }
runner_pid() { pgrep -f "local-runner $url/ $1$"; }
"$cli" dashboard --server local --port "$port" --no-open
trap '"$cli" down --port "$port"' EXIT
first=$(session)
pid=$(runner_pid "$first")
[[ $pid =~ ^[0-9]+$ ]]
instance | jq -e '.container == true and .ownRunner == false'
engine=$(cat "$KUGG_FACTORY_HOME/serve-$port.engine")
case "$engine" in docker|podman) ;; *) exit 1 ;; esac
container() { "$engine" ps -q --filter "label=io.kugg.session=$1"; }
"$engine" exec "$(container "$first")" touch /data/volume-check
"$cli" start --port "$port"
test "$(session)" = "$first"
test "$(runner_pid "$first")" = "$pid"
"$cli" down --port "$port"
for _ in {1..20}; do
    if ! runner_pid "$first" >/dev/null; then break; fi
    sleep 0.5
done
if runner_pid "$first" >/dev/null; then exit 1; fi
"$cli" dashboard --server local --port "$port" --no-open
second=$(session)
test "$second" != "$first"
"$engine" exec "$(container "$second")" test -e /data/volume-check
runner_pid "$second" >/dev/null
