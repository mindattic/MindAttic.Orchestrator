#!/usr/bin/env bash
# Builds the Orchestrator's headless projects for linux-x64 and prints what builds (M.ORCH-T4252);
# --run then starts each host in an isolated folder and records how far it gets (M.ORCH-T4253).
# Run inside Linux (WSL Ubuntu) with the .NET SDK installed; tools/linux-check.ps1 runs it there.
# Usage: linux-check.sh [--run|--plan] [--rid <rid>] [--no-build] [repo-dir] [out-dir]   (out-dir holds each project's build and log; default /tmp/linux-check)
# --rid linux-arm64 (M.ORCH-T4254) publishes self-contained for that runtime (linux-x64, the default, builds framework-dependent) and prints one
# "NATIVE <project> <package> no-<rid>-asset" line per NuGet package that ships native files for some runtime but none for the target;
# --no-build (for a box with no .NET SDK, e.g. an arm64 Pi) skips every build and runs the self-contained hosts already in out-dir.
# Build mode prints one "RESULT <project> <ok|FAIL> <errors> <warnings>" line per project and exits 1 when any fails.
# --run starts each host from the builds in out-dir (building a missing one first) and prints one
# "HOST <name> <started|not-started> <up-seconds> <exit|running> <listening|-|no> <ok|FAIL|-> <class>" line per host, writes
# out-dir/run/run.json, and exits 1 when any host failed; --plan lists the hosts and their checks.
# --test (M.ORCH-T4255; the owner starts it) builds the test projects without the WPF app (tools/linux-check/tests.linux.props), then runs them
# with dotnet test in the same isolated HOME and XDG folders --run uses, printing one
# "TESTPROJ <project> <built|BUILD-FAIL> <passed> <failed> <skipped>" line per project, "FAILED <project> <text>" for the first failures,
# and writing out-dir/test/tests.json (results per test class); exits 1 when a project fails to build or has a failing test.
set -u
mode=build
rid=linux-x64
nobuild=0
while [ $# -gt 0 ]; do
    case "$1" in
        --run) mode=run; shift ;;
        --plan) mode=plan; shift ;;
        --test) mode=test; shift ;;
        --rid) rid="${2:?--rid needs a runtime identifier}"; shift 2 ;;
        --no-build) nobuild=1; shift ;;
        *) break ;;
    esac
done
selfc=0
{ [ "$rid" != linux-x64 ] || [ "$nobuild" = 1 ]; } && selfc=1
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="${1:-$(cd "$here/.." && pwd)}"
out="${2:-/tmp/linux-check}"
wait_s="${LINUX_CHECK_WAIT:-20}"
projects=(Core Term TermHost Gateway Daemon UiHost Cli Rendezvous)
testprojects=(MindAttic.Orchestrator.Tests MindAttic.Orchestrator.Platform.Tests MindAttic.Orchestrator.Blazor.Tests)

hosts_plan() {
    cat <<'PLAN'
UiHost      starts; writes its discovery and token files user-only (mode 600 or 700, no group or other bits)
Gateway     starts on a free loopback port; GET /health answers
Daemon      starts (orchestrator daemon) with nothing to dispatch; stays up the whole wait
TermHost    hosts /bin/sh -c echo and exits 0 when the shell ends
Rendezvous  started with no mesh certificate: records how far it gets (expected to refuse to run)
Cli         orchestrator --version prints a version and exits 0
PLAN
}

if [ "$mode" = plan ]; then hosts_plan; exit 0; fi

[ "$nobuild" = 1 ] || command -v dotnet >/dev/null || { echo "dotnet is not installed in this Linux; install the .NET SDK first." >&2; exit 2; }
mkdir -p "$out"

build_one() {
    local p="$1" name="MindAttic.Orchestrator.$1" log="$out/$1.log" code errors warnings
    if [ "$selfc" = 1 ]; then
        dotnet publish "$repo/src/$name/$name.csproj" -c Release -r "$rid" --self-contained true \
            -p:EnableWindowsTargeting=true -o "$out/$p" >"$log" 2>&1
    else
        dotnet build "$repo/src/$name/$name.csproj" -c Release -r "$rid" --self-contained false \
            -p:EnableWindowsTargeting=true -o "$out/$p" >"$log" 2>&1
    fi
    code=$?
    errors=$(grep -c ': error ' "$log")
    warnings=$(grep -c ': warning ' "$log")
    if [ "$code" -eq 0 ]; then state=ok; else state=FAIL; fi
    echo "RESULT $p $state $errors $warnings"
    [ "$rid" != linux-x64 ] && native_findings "$p" "$repo/src/$name/obj/project.assets.json"
    return "$code"
}

# Lists each package the project restored that carries native files for some runtime but none for $rid.
native_findings() {
    local p="$1" assets="$2" lib pkg dir
    [ -f "$assets" ] || return 0
    local cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
    for lib in $(grep -oE '^ {4}"[A-Za-z0-9._-]+/[0-9][^"]*": \{' "$assets" | sed -E 's/^ +"([^"]+)".*/\1/' | sort -u); do
        pkg="${lib%%/*}"
        dir="$cache/$(printf '%s' "$pkg" | tr 'A-Z' 'a-z')/${lib#*/}"
        [ -d "$dir/runtimes" ] || continue
        ls -d "$dir"/runtimes/*/native >/dev/null 2>&1 || continue
        ls -d "$dir"/runtimes/"$rid"*/native >/dev/null 2>&1 || echo "NATIVE $p $pkg no-$rid-asset"
    done
}

if [ "$mode" = build ]; then
    failed=0
    for p in "${projects[@]}"; do build_one "$p" || failed=1; done
    exit $failed
fi

# ---- --run: every host in a folder of its own, never the real data folder, mesh or database ----
if [ "$mode" = test ]; then root="$out/test"; else root="$out/run"; fi
rm -rf "$root"
mkdir -p "$root/home" "$root/data" "$root/config" "$root/cache" "$root/state" "$root/tmp" "$root/logs" "$root/runtime"
chmod 700 "$root/runtime"
free_port() {
    local p
    for _ in $(seq 1 50); do
        p=$((20000 + RANDOM % 40000))
        (exec 3<>"/dev/tcp/127.0.0.1/$p") 2>/dev/null || { echo "$p"; return; }
    done
    echo 0
}
pids=()
cleanup() { for p in "${pids[@]:-}"; do [ -n "$p" ] && kill "$p" 2>/dev/null; done; sleep 1; for p in "${pids[@]:-}"; do [ -n "$p" ] && kill -9 "$p" 2>/dev/null; done; }
trap cleanup EXIT

isolated() {
    env -i PATH="$PATH" DOTNET_ROOT="${DOTNET_ROOT:-}" DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 \
        HOME="$root/home" XDG_DATA_HOME="$root/data" XDG_CONFIG_HOME="$root/config" XDG_CACHE_HOME="$root/cache" \
        XDG_STATE_HOME="$root/state" XDG_RUNTIME_DIR="$root/runtime" TMPDIR="$root/tmp" "$@"
}

# Masks long token-like runs and key=value secrets so a log line is safe to keep.
redact() { sed -E 's/(token|key|password|secret|code|bearer)([=: "]+)[^ ",]+/\1\2<redacted>/Ig; s/[A-Za-z0-9+\/_-]{32,}/<redacted>/g'; }
json() { printf '%s' "$1" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g' | tr -d '\r\n\t'; }

classify() {
    local line="$1" re cls
    [ -z "$line" ] && { echo "-"; return; }
    while IFS=$'\t' read -r re cls; do
        case "$re" in ''|'#'*) continue ;; esac
        if printf '%s' "$line" | grep -Eiq -- "$re"; then echo "$cls"; return; fi
    done <"$here/linux-check/seams.tsv"
    echo "unclassified"
}

first_error() {
    local log="$1" line
    line=$(grep -m1 -E '[A-Za-z.]+(Exception|Error): |Unhandled exception|\[FTL\]|\[ERR\]|Fatal|failed' "$log" 2>/dev/null | redact | cut -c1-300)
    local frame
    frame=$(grep -m1 -E '^\s+at MindAttic\.' "$log" 2>/dev/null | sed -E 's/^\s+//' | cut -c1-200)
    [ -n "$frame" ] && line="$line | $frame"
    printf '%s' "$line"
}

failed=0

# ---- --test: build the tests off the WPF app with the normal HOME (restore needs the NuGet cache), run them isolated ----
if [ "$mode" = test ]; then
    drop="$root/dropped-test-files.txt"
    ( cd "$repo/tests/MindAttic.Orchestrator.Tests" && grep -rlE --include='*.cs' \
        'MindAttic\.Orchestrator\.Wpf|MindAttic\.Orchestrator\.WpfShell|Orchestrator\.Term\.Wpf|TermViewer|System\.Windows|OffScreenWindow' . \
        | sed 's|^\./||' | sort ) >"$drop"
    echo "DROPPED $(wc -l <"$drop") test files that need the WPF app (list: $drop)"
    tresults=()
    for t in "${testprojects[@]}"; do
        proj="$repo/tests/$t/$t.csproj" tout="$out/tests/$t" tlog="$root/logs/$t.build.log" rlog="$root/logs/$t.test.log" trx="$root/trx/$t"
        mkdir -p "$trx"
        if ! dotnet build "$proj" -c Release -p:EnableWindowsTargeting=true -p:LinuxCheck=true -p:LinuxCheckExcludeFile="$drop" -o "$tout" >"$tlog" 2>&1; then
            echo "TESTPROJ $t BUILD-FAIL 0 0 0"
            grep -m3 ': error ' "$tlog" | redact | cut -c1-300 | while IFS= read -r l; do echo "FAILED $t $l"; done
            tresults+=("{\"project\":\"$t\",\"built\":false,\"passed\":0,\"failed\":0,\"skipped\":0,\"classes\":[]}")
            failed=1; continue
        fi
        isolated dotnet test "$proj" -c Release --no-build -o "$tout" -p:LinuxCheck=true -p:LinuxCheckExcludeFile="$drop" \
            --logger "trx;LogFileName=$trx/results.trx" >"$rlog" 2>&1 || failed=1
        counts=$(grep -oE '<UnitTestResult [^>]*>' "$trx/results.trx" 2>/dev/null | sed -E 's/.*testName="([^"]*)".*outcome="([^"]*)".*/\2 \1/' \
            | awk '{ o=$1; n=$2; sub(/\(.*/, "", n); sub(/\.[^.]*$/, "", n);
                     if (o=="Passed") p[n]++; else if (o=="Failed") f[n]++; else s[n]++; c[n]=1 }
                   END { for (n in c) printf "%s %d %d %d\n", n, p[n], f[n], s[n] }' | sort)
        tp=0; tf=0; ts=0; cls=""
        while read -r n p f s; do
            [ -z "$n" ] && continue
            tp=$((tp + p)); tf=$((tf + f)); ts=$((ts + s))
            cls="${cls:+$cls,}{\"class\":\"$(json "$n")\",\"passed\":$p,\"failed\":$f,\"skipped\":$s}"
        done <<<"$counts"
        [ "$tf" -gt 0 ] && failed=1
        [ -s "$trx/results.trx" ] || { failed=1; echo "FAILED $t no results were written: $(grep -m1 -E 'error|Error|failed' "$rlog" | redact | cut -c1-250)"; }
        echo "TESTPROJ $t built $tp $tf $ts"
        grep -E '^\s+Failed ' "$rlog" | head -5 | redact | cut -c1-300 | while IFS= read -r l; do echo "FAILED $t ${l#"${l%%[![:space:]]*}"}"; done
        tresults+=("{\"project\":\"$t\",\"built\":true,\"passed\":$tp,\"failed\":$tf,\"skipped\":$ts,\"classes\":[$cls]}")
    done
    {
        printf '{"checkedAt":"%s","arch":"%s","dropped":%s,"projects":[' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$(uname -m)" "$(wc -l <"$drop")"
        first=1; for r in "${tresults[@]}"; do [ $first = 1 ] || printf ','; first=0; printf '%s' "$r"; done
        printf ']}\n'
    } >"$root/tests.json"
    echo "Recorded in $root/tests.json"
    exit $failed
fi

results=()
record() { # name state up exit listening check error
    local name="$1" state="$2" up="$3" ex="$4" lis="$5" chk="$6" err="$7" cls
    [ "$chk" = FAIL ] && { failed=1; cls=$(classify "$err"); } || cls="-"
    echo "HOST $name $state $up $ex $lis $chk $cls"
    results+=("{\"host\":\"$name\",\"started\":$([ "$state" = started ] && echo true || echo false),\"upSeconds\":$up,\"exit\":\"$ex\",\"listening\":\"$lis\",\"check\":\"$chk\",\"class\":\"$(json "$cls")\",\"error\":\"$(json "$err")\"}")
}

exe() { echo "$out/$1/MindAttic.Orchestrator.$1.dll"; }
ensure_built() {
    [ "$nobuild" = 1 ] && return 0
    [ -f "$(exe "$1")" ] || [ -f "$out/$1/orchestrator.dll" ] || build_one "$1" >/dev/null
}

# run_host <name> <wait-for-exit yes|no> <check function> <command...>
run_host() {
    local name="$1" until_exit="$2" check="$3"; shift 3
    local log="$root/logs/$name.log" start end pid up=0 ex=running lis="-" chk="-" err=""
    start=$SECONDS
    isolated "$@" >"$log" 2>&1 &
    pid=$!
    pids+=("$pid")
    local i
    for i in $(seq 1 "$wait_s"); do
        sleep 1
        kill -0 "$pid" 2>/dev/null || break
        [ "$until_exit" = no ] && "$check" probe "$pid" && break
    done
    end=$SECONDS; up=$((end - start))
    if kill -0 "$pid" 2>/dev/null; then
        "$check" final "$pid" && chk=ok || chk=FAIL
        kill "$pid" 2>/dev/null; sleep 1; kill -9 "$pid" 2>/dev/null
        wait "$pid" 2>/dev/null
    else
        wait "$pid" 2>/dev/null; ex=$?
        "$check" final "$pid" && chk=ok || chk=FAIL
    fi
    lis=$LISTENING
    err=$(first_error "$log")
    [ "$chk" = FAIL ] && [ -z "$err" ] && err="$CHECK_NOTE"
    record "$name" started "$up" "$ex" "$lis" "$chk" "$err"
}

LISTENING="-"; CHECK_NOTE=""

check_gateway() {
    LISTENING=no
    curl -ksf -m 3 "https://127.0.0.1:$GW_PORT/health" >/dev/null 2>&1 && { LISTENING=listening; return 0; }
    CHECK_NOTE="GET /health did not answer"; return 1
}
check_uihost() {
    local f mode ok=1
    f=$(find "$root/data" "$root/config" "$root/runtime" -type f \( -name 'uihost*.json' -o -name '*.token' -o -name '*token*' \) 2>/dev/null)
    [ -z "$f" ] && { CHECK_NOTE="no discovery or token file written"; LISTENING=no; return 1; }
    LISTENING=listening
    for x in $f; do mode=$(stat -c %a "$x"); case "$mode" in ?00) ;; *) ok=0; CHECK_NOTE="file mode $mode is not user-only: ${x#$root/}" ;; esac; done
    [ "$ok" = 1 ]
}
check_stays_up() { [ "$1" = probe ] && return 1; kill -0 "$2" 2>/dev/null || { CHECK_NOTE="exited during the wait"; return 1; }; }
check_exits_zero() { [ "$1" = probe ] && return 1; kill -0 "$2" 2>/dev/null && { CHECK_NOTE="still running after the wait"; return 1; }; return 0; }

ensure_built Gateway; ensure_built UiHost; ensure_built Cli; ensure_built TermHost; ensure_built Rendezvous
if [ "$selfc" = 1 ]; then
    launch=()
    cli="$out/Cli/orchestrator"
    exe() { echo "$out/$1/MindAttic.Orchestrator.$1"; }
else
    launch=(dotnet)
    cli="$out/Cli/orchestrator.dll"
fi

run_host UiHost no check_uihost "${launch[@]}" "$(exe UiHost)"
GW_PORT=$(free_port)
run_host Gateway no check_gateway "${launch[@]}" "$(exe Gateway)" --bind 127.0.0.1 --port "$GW_PORT" --data-dir "$root/data/gateway"
run_host Daemon no check_stays_up "${launch[@]}" "$cli" daemon
run_host TermHost yes check_exits_zero "${launch[@]}" "$(exe TermHost)" --unlisted --id linuxcheck --linger 1 -- /bin/sh -c 'echo linux-check'
run_host Rendezvous no check_stays_up "${launch[@]}" "$(exe Rendezvous)" --bind 127.0.0.1 --port "$(free_port)" --echo-port "$(free_port)"
run_host Cli yes check_exits_zero "${launch[@]}" "$cli" --version

{
    printf '{"checkedAt":"%s","host":"%s","arch":"%s","waitSeconds":%s,"hosts":[' "$(date -u +%Y-%m-%dT%H:%M:%SZ)" "$rid" "$(uname -m)" "$wait_s"
    first=1; for r in "${results[@]}"; do [ $first = 1 ] || printf ','; first=0; printf '%s' "$r"; done
    printf ']}\n'
} >"$root/run.json"
echo "Recorded in $root/run.json"
exit $failed
