#!/usr/bin/env bash
# Builds the Orchestrator's headless projects for linux-x64 and prints what builds (M.ORCH-T4252).
# Run inside Linux (WSL Ubuntu) with the .NET SDK installed; tools/linux-check.ps1 runs it there.
# Usage: linux-check.sh [repo-dir] [out-dir]   (out-dir holds each project's build and log; default /tmp/linux-check)
# Prints one "RESULT <project> <ok|FAIL> <errors> <warnings>" line per project and exits 1 when any fails.
set -u
repo="${1:-$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)}"
out="${2:-/tmp/linux-check}"
projects=(Core Term TermHost Gateway Daemon UiHost Cli Rendezvous)

command -v dotnet >/dev/null || { echo "dotnet is not installed in this Linux; install the .NET SDK first." >&2; exit 2; }
mkdir -p "$out"
failed=0
for p in "${projects[@]}"; do
    name="MindAttic.Orchestrator.$p"
    log="$out/$p.log"
    dotnet build "$repo/src/$name/$name.csproj" -c Release -r linux-x64 --self-contained false \
        -p:EnableWindowsTargeting=true -o "$out/$p" >"$log" 2>&1
    code=$?
    errors=$(grep -c ': error ' "$log")
    warnings=$(grep -c ': warning ' "$log")
    if [ "$code" -eq 0 ]; then state=ok; else state=FAIL; failed=1; fi
    echo "RESULT $p $state $errors $warnings"
done
exit $failed
