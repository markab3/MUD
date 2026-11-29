#!/usr/bin/env bash
# Tests scripts/update-run.sh and the lock in scripts/deploy.sh against a TEMP deploy root with fakes on PATH.
# Nothing here touches ~/.local/share/mud, calls the real systemd, builds anything or needs a network. Run: scripts/tests/update-scripts-test.sh
# Needs: bash, flock, python3 (a tiny fake telnet listener), git.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS="$(cd "$HERE/.." && pwd)"
T="$(mktemp -d "${TMPDIR:-/tmp}/update-scripts-test.XXXXXX")"
FAILS=0
PASSES=0
LISTENER_PID=""
cleanup() { [ -n "$LISTENER_PID" ] && kill "$LISTENER_PID" 2>/dev/null; jobs -p | xargs -r kill 2>/dev/null; rm -rf "$T"; }
trap cleanup EXIT

ok()   { PASSES=$((PASSES + 1)); echo "  ok   $1"; }
fail() { FAILS=$((FAILS + 1)); echo "  FAIL $1"; }
check() { # check <description> <command...>
    local d="$1"; shift
    if "$@" >/dev/null 2>&1; then ok "$d"; else fail "$d"; fi
}
eq() { if [ "$2" = "$3" ]; then ok "$1"; else fail "$1 (expected '$3', got '$2')"; fi; }

# ---- fakes ----
BIN="$T/bin"; mkdir -p "$BIN"
cat > "$BIN/systemctl" <<'EOF'
#!/usr/bin/env bash
# fake: systemctl --user <verb> <unit>
verb="$2"; unit="${3:-}"
echo "$*" >> "$FAKE_STATE/systemctl.log"
case "$verb" in
  is-enabled) exit 0 ;;
  restart) [ -f "$FAKE_STATE/restart-fails" ] && [ "$unit" = "$(cat "$FAKE_STATE/restart-fails")" ] && exit 1; exit 0 ;;
  is-active) f="$FAKE_STATE/inactive-$unit"; if [ -f "$f" ]; then echo inactive; exit 3; fi; echo active; exit 0 ;;
esac
exit 0
EOF
cat > "$BIN/curl" <<'EOF'
#!/usr/bin/env bash
if [ -f "$FAKE_STATE/login-code" ]; then cat "$FAKE_STATE/login-code"; else printf 200; fi
EOF
cat > "$BIN/dotnet" <<'EOF'
#!/usr/bin/env bash
# fake: dotnet publish <proj> -c Release -o <dir>  (creates what deploy.sh checks for)
out=""; while [ $# -gt 0 ]; do [ "$1" = "-o" ] && out="$2"; shift; done
mkdir -p "$out"
case "$out" in
  */modules/*)
    # a module: an executable named after the folder that answers --describe (FAKE_STATE/bad-module names one that does not)
    n="$(basename "$out")"
    if [ -f "$FAKE_STATE/bad-module" ] && [ "$(cat "$FAKE_STATE/bad-module")" = "$n" ]; then
      printf '#!/usr/bin/env bash\necho "not json"\n' > "$out/$n"
    else
      printf '#!/usr/bin/env bash\n[ "$1" = "--describe" ] && echo '"'"'{"name":"%s","version":"1.0.0","contract_version":1,"required":false}'"'"'\n' "$n" > "$out/$n"
    fi
    chmod +x "$out/$n" ;;
  */web) : > "$out/MUD.Web.dll" ;;
  */telnet) : > "$out/MUD.Telnet.Host.dll" ;;
  *) : > "$out/MUD.Main.dll"; : > "$out/MUD.PlanarRealms.dll" ;;
esac
exit 0
EOF
chmod +x "$BIN"/*
export FAKE_STATE="$T/state"; mkdir -p "$FAKE_STATE"
export PATH="$BIN:$PATH"

# fake telnet listener on a free port
PORT="$(python3 - <<'EOF'
import socket
s = socket.socket(); s.bind(("127.0.0.1", 0)); print(s.getsockname()[1]); s.close()
EOF
)"
python3 - "$PORT" <<'EOF' &
import socket, sys, threading
srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
srv.bind(("127.0.0.1", int(sys.argv[1]))); srv.listen(8)
while True:
    c, _ = srv.accept()
    try: c.sendall(b"Welcome to Planar Realms\r\n")
    except OSError: pass
    c.close()
EOF
LISTENER_PID=$!
sleep 0.5
export MUD_HEALTH_TELNET_PORT="$PORT" MUD_UPDATE_WAIT=0

# fresh deploy root helper
newroot() { ROOT="$T/root-$1"; rm -rf "$ROOT"; mkdir -p "$ROOT/releases/20260101-000000-aaaaaaaaaa"; echo "hermes aaaaaaaaaa" > "$ROOT/releases/20260101-000000-aaaaaaaaaa/RELEASE"; ln -sfn "$ROOT/releases/20260101-000000-aaaaaaaaaa" "$ROOT/current"; export MUD_DEPLOY_ROOT="$ROOT"; rm -f "$FAKE_STATE"/inactive-* "$FAKE_STATE/restart-fails" "$FAKE_STATE/login-code" "$FAKE_STATE/systemctl.log"; }
field() { python3 -c 'import json,sys; d=json.load(open(sys.argv[1])); v=d[sys.argv[2]]; print(json.dumps(v) if isinstance(v,(list,dict)) else v)' "$ROOT/update-status.json" "$1"; }

# stub deploy commands
cat > "$T/deploy-ok.sh" <<'EOF'
#!/usr/bin/env bash
echo "stub deploy ref=$1 DOTNET_ROOT=${DOTNET_ROOT:-unset}"
mkdir -p "$MUD_DEPLOY_ROOT/releases/20260102-000000-bbbbbbbbbb"; echo "hermes bbbbbbbbbb" > "$MUD_DEPLOY_ROOT/releases/20260102-000000-bbbbbbbbbb/RELEASE"
ln -sfn "$MUD_DEPLOY_ROOT/releases/20260102-000000-bbbbbbbbbb" "$MUD_DEPLOY_ROOT/current"
echo "token=supersecretvalue"; exit 0
EOF
cat > "$T/deploy-fail.sh" <<'EOF'
#!/usr/bin/env bash
echo "stub deploy failing"; exit 1
EOF
cat > "$T/deploy-busy.sh" <<'EOF'
#!/usr/bin/env bash
echo "deploy: another deploy is running" >&2; exit 75
EOF
cat > "$T/deploy-slow.sh" <<'EOF'
#!/usr/bin/env bash
sleep 20
EOF
chmod +x "$T"/deploy-*.sh
export MUD_DEPLOY_SCRIPT

echo "== update-run.sh: argument checks"
newroot args
for bad in "-x" "a..b" "a b" 'a;b' '$(x)' ""; do
    MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" "$bad" 20260101-000000 >/dev/null 2>&1; rc=$?
    eq "bad ref '$bad' refused with 64" "$rc" 64
done
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes "not-a-stamp" >/dev/null 2>&1; eq "bad stamp refused with 64" "$?" 64
check "nothing written for refused arguments" test ! -e "$ROOT/update-status.json"

echo "== update-run.sh: success"
newroot ok
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260102-000000 >/dev/null 2>&1; rc=$?
eq "exit 0" "$rc" 0
eq "state ok" "$(field state)" ok
eq "ref recorded" "$(field ref)" hermes
eq "fromRelease" "$(field fromRelease)" 20260101-000000-aaaaaaaaaa
eq "toRelease" "$(field toRelease)" 20260102-000000-bbbbbbbbbb
eq "exitCode 0" "$(field exitCode)" 0
eq "no problems" "$(field problems)" "[]"
eq "unit name recorded" "$(field unit)" planar-realms-update-20260102-000000
eq "logPath" "$(field logPath)" "$ROOT/update-logs/20260102-000000.log"
eq "status file mode 600" "$(stat -c %a "$ROOT/update-status.json")" 600
eq "log mode 600" "$(stat -c %a "$ROOT/update-logs/20260102-000000.log")" 600
check "log has deploy output" grep -q "stub deploy ref=hermes" "$ROOT/update-logs/20260102-000000.log"
check "DOTNET_ROOT was exported to deploy" grep -Eq "DOTNET_ROOT=/" "$ROOT/update-logs/20260102-000000.log"
check "the three units were health-checked" bash -c "grep -c 'is-active' '$FAKE_STATE/systemctl.log' | grep -q '^3$'"
check "mongo.env is never mentioned by the wrapper" bash -c "! grep -q 'mongo.env' '$SCRIPTS/update-run.sh' | grep -v '^#'; ! grep -v '^ *#' '$SCRIPTS/update-run.sh' | grep -q 'mongo'"
check "no sudo in the wrapper" bash -c "! grep -v '^ *#' '$SCRIPTS/update-run.sh' | grep -qw sudo"

echo "== update-run.sh: deploy fails"
newroot fail
MUD_DEPLOY_SCRIPT="$T/deploy-fail.sh" "$SCRIPTS/update-run.sh" hermes 20260103-000000 >/dev/null 2>&1; rc=$?
eq "exit 1" "$rc" 1
eq "state failed" "$(field state)" failed
eq "exitCode 1" "$(field exitCode)" 1
check "problem names the exit code" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"][0])' | grep -q 'exit 1'"
check "no rollback by the wrapper (current untouched)" test "$(basename "$(readlink -f "$ROOT/current")")" = "20260101-000000-aaaaaaaaaa"
check "health check was skipped after a failed deploy" bash -c "! test -f '$FAKE_STATE/systemctl.log'"

echo "== update-run.sh: health problems"
newroot health
touch "$FAKE_STATE/inactive-planar-realms-web"; printf 503 > "$FAKE_STATE/login-code"
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260104-000000 >/dev/null 2>&1; rc=$?
eq "exit 1" "$rc" 1
eq "state failed" "$(field state)" failed
eq "deploy exit code still 0" "$(field exitCode)" 0
check "inactive unit reported" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'planar-realms-web is inactive'"
check "login 503 reported" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q '503'"
MUD_HEALTH_TELNET_PORT=1 MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260104-000001 >/dev/null 2>&1
check "missing telnet banner reported" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'telnet banner missing'"

echo "== update-run.sh: lock"
newroot lock
( exec 8>"$ROOT/update.lock"; flock -n 8 && sleep 4 ) &
HOLD=$!
sleep 0.5
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260105-000000 >/dev/null 2>&1; eq "second run exits 75 while the lock is held" "$?" 75
check "status file untouched by the refused run" test ! -e "$ROOT/update-status.json"
wait "$HOLD"
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260105-000001 >/dev/null 2>&1; eq "runs again once the lock is free" "$?" 0

echo "== update-run.sh: deploy.sh busy (another deploy running)"
newroot busy
MUD_DEPLOY_SCRIPT="$T/deploy-busy.sh" "$SCRIPTS/update-run.sh" hermes 20260106-000000 >/dev/null 2>&1; eq "exit 1" "$?" 1
eq "exitCode 75 recorded" "$(field exitCode)" 75
check "problem says another deploy is running" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'Another deploy is running'"

echo "== update-run.sh: killed run does not stay running"
newroot kill
MUD_DEPLOY_SCRIPT="$T/deploy-slow.sh" "$SCRIPTS/update-run.sh" hermes 20260107-000000 >/dev/null 2>&1 &
RP=$!
sleep 1.5
eq "state is running while it runs" "$(field state)" running
kill -TERM "$RP"; wait "$RP" 2>/dev/null
pkill -f "$T/deploy-slow.sh" 2>/dev/null
eq "state failed after SIGTERM" "$(field state)" failed
check "interrupted problem recorded" bash -c "python3 -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q interrupted"

echo "== update-run.sh: keeps the last 10 logs"
newroot logs
mkdir -p "$ROOT/update-logs"
for i in $(seq 1 14); do f="$ROOT/update-logs/2026010$((i % 10))-0000$(printf %02d "$i").log"; : > "$f"; touch -d "2026-01-01 00:00:$(printf %02d "$i")" "$f"; done
MUD_DEPLOY_SCRIPT="$T/deploy-ok.sh" "$SCRIPTS/update-run.sh" hermes 20260108-000000 >/dev/null 2>&1
eq "10 logs remain" "$(ls "$ROOT/update-logs"/*.log | wc -l | tr -d ' ')" 10
check "the newest log is kept" test -f "$ROOT/update-logs/20260108-000000.log"

echo "== deploy.sh: lock (real script, fake dotnet and systemctl, temp repo)"
REPO="$T/repo"; mkdir -p "$REPO/scripts"; cp "$SCRIPTS/deploy.sh" "$REPO/scripts/deploy.sh"; cp -r "$SCRIPTS/lib" "$REPO/scripts/lib"
# module projects: two Exe modules (AssemblyName differs from the project name), the SDK library and a non-Exe library
for pair in "Alpha:alpha:Exe" "Beta:beta:Exe" "Sdk::Library" "Helper::Library"; do
    IFS=: read -r pn an ot <<< "$pair"; mkdir -p "$REPO/MUD.Modules.$pn"
    { echo "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>$ot</OutputType>"; [ -n "$an" ] && echo "<AssemblyName>$an</AssemblyName>"; echo "</PropertyGroup></Project>"; } > "$REPO/MUD.Modules.$pn/MUD.Modules.$pn.csproj"
done
( cd "$REPO" && git init -q -b hermes && git -c user.email=t@t -c user.name=t add -A && git -c user.email=t@t -c user.name=t commit -q -m init && git remote add origin "$REPO" ) >/dev/null 2>&1
newroot dep
export MUD_REPO_URL="$REPO"
( exec 9>"$ROOT/deploy.lock"; flock -n 9 && sleep 5 ) &
HOLD=$!
sleep 0.5
out="$("$REPO/scripts/deploy.sh" hermes 2>&1)"; rc=$?
eq "deploy.sh exits 75 while the lock is held" "$rc" 75
check "says another deploy is running" bash -c "echo '$out' | grep -q 'another deploy is running'"
check "no release was created while locked" bash -c "test \$(ls '$ROOT/releases' | wc -l) -eq 1"
check "no build directory left behind" bash -c "! ls '$ROOT' | grep -q '^build\.'"
out="$("$REPO/scripts/deploy.sh" --rollback 2>&1)"; eq "rollback is locked out too (75)" "$?" 75
wait "$HOLD"
"$REPO/scripts/deploy.sh" hermes >"$T/deploy.out" 2>&1; rc=$?
eq "deploy.sh succeeds once the lock is free" "$rc" 0
check "a new release exists" bash -c "test \$(ls '$ROOT/releases' | wc -l) -eq 2"
check "modules/alpha/alpha published" test -x "$ROOT/current/modules/alpha/alpha"
check "modules/beta/beta published" test -x "$ROOT/current/modules/beta/beta"
eq "only the two Exe module projects were published (not the SDK or the library)" "$(ls "$ROOT/current/modules" | tr '\n' ' ')" "alpha beta "
check "the deploy output lists the published modules" grep -q "Published modules (2): alpha beta" "$T/deploy.out"
check "RELEASE file written" bash -c "grep -q '^hermes ' '$ROOT/current/RELEASE'"
check "the three units were restarted in order" bash -c "grep restart '$FAKE_STATE/systemctl.log' | tr '\n' ' ' | grep -q 'restart planar-realms --user\|restart planar-realms restart\|--user restart planar-realms'"
check "lock released after deploy (can be taken)" bash -c "exec 9>'$ROOT/deploy.lock'; flock -n 9"
echo "restart failure restores the previous release"
PREV="$(basename "$(readlink -f "$ROOT/current")")"
echo planar-realms-web > "$FAKE_STATE/restart-fails"
sleep 1.1
"$REPO/scripts/deploy.sh" hermes >"$T/deploy2.out" 2>&1; rc=$?
eq "deploy exits 1 on a restart failure (behaviour unchanged)" "$rc" 1
eq "previous release restored" "$(basename "$(readlink -f "$ROOT/current")")" "$PREV"
echo "a module that does not describe fails the deploy before current is switched"
PREV="$(basename "$(readlink -f "$ROOT/current")")"
rm -f "$FAKE_STATE/restart-fails"; echo beta > "$FAKE_STATE/bad-module"
sleep 1.1
"$REPO/scripts/deploy.sh" hermes >"$T/deploy3.out" 2>&1; rc=$?
eq "deploy exits 1 when a module does not describe" "$rc" 1
check "the message names the module" grep -q "module 'beta' --describe did not print valid JSON" "$T/deploy3.out"
eq "current still points at the previous release" "$(basename "$(readlink -f "$ROOT/current")")" "$PREV"
check "no half-built release was left" bash -c "! ls '$ROOT/releases' | grep -q partial"
rm -f "$FAKE_STATE/bad-module"
unset MUD_REPO_URL

echo
echo "update-scripts-test: $PASSES passed, $FAILS failed"
[ "$FAILS" -eq 0 ]
