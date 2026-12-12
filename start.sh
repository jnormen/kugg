#!/bin/sh
# Start the local server by default. Forward other commands to the Kugg CLI.
set -eu
cd "$(dirname "$0")"
if [ "$#" -eq 0 ]; then set -- start; fi
if [ "$#" -eq 1 ] && [ "$1" = stop ]; then set -- down; fi
exec dotnet run --project src/Kugg.Cli -c Release -- "$@"
