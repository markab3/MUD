#!/usr/bin/env bash
# Tests the component flow of scripts/update-run.sh (check, build, countdown, abort, cutover, health) against a TEMP deploy root, a temp git
# repository as the remote, a FAKE deploy.sh and fake systemctl/curl on PATH. Nothing here touches ~/.local/share/mud, real systemd, a real build or
# the network. Run: scripts/tests/update-component-test.sh        Needs: bash, git, python3, flock.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS="$(cd "$HERE/.." && pwd)"
T="$(mktemp -d "${TMPDIR:-/tmp}/update-component-test.XXXXXX")"
FAILS=0; PASSES=0
PIDS=()
cleanup() { for p in "${PIDS[@]+"${PIDS[@]}"}"; do kill "$p" 2>/dev/null; done; jobs -p | xargs -r kill 2>/dev/null; rm -rf "$T"; }
trap cleanup EXIT
ok()   { PASSES=$((PASSES + 1)); echo "  ok   $1"; }
fail() { FAILS=$((FAILS + 1)); echo "  FAIL $1"; }
check() { local d="$1"; shift; if "$@" >/dev/null 2>&1; then ok "$d"; else fail "$d"; fi; }
eq() { if [ "$2" = "$3" ]; then ok "$1"; else fail "$1 (expected '$3', got '$2')"; fi; }

# ---- the remote: a temp repository with two commits on hermes ----
REMOTE="$T/remote"; mkdir -p "$REMOTE"
( cd "$REMOTE" && git init -q -b hermes && echo one > f && git -c user.email=t@t -c user.name=t add -A && git -c user.email=t@t -c user.name=t commit -q -m one ) >/dev/null 2>&1
C1="$(git -C "$REMOTE" rev-parse HEAD)"
( cd "$REMOTE" && echo two > f && git -c user.email=t@t -c user.name=t commit -q -am two ) >/dev/null 2>&1
C2="$(git -C "$REMOTE" rev-parse HEAD)"
export MUD_REPO_URL="$REMOTE"

# ---- fakes ----
BIN="$T/bin"; mkdir -p "$BIN"
export FAKE_STATE="$T/state"; mkdir -p "$FAKE_STATE"
cat > "$BIN/systemctl" <<'EOF'
#!/usr/bin/env bash
verb="$2"; unit="${3:-}"
echo "$verb $unit" >> "$FAKE_STATE/systemctl.log"
case "$verb" in
  restart) [ -f "$FAKE_STATE/restart-fails" ] && [ "$unit" = "$(cat "$FAKE_STATE/restart-fails")" ] && exit 1
           # a restarted core/web writes its running record with the commit of the release current points at
           [ -x "$FAKE_STATE/on-restart" ] && "$FAKE_STATE/on-restart" "$unit"
           exit 0 ;;
  is-active) f="$FAKE_STATE/inactive-$unit"; if [ -f "$f" ]; then echo inactive; exit 3; fi; echo active; exit 0 ;;
esac
exit 0
EOF
cat > "$BIN/curl" <<'EOF'
#!/usr/bin/env bash
if [ -f "$FAKE_STATE/login-code" ]; then cat "$FAKE_STATE/login-code"; else printf 200; fi
EOF
chmod +x "$BIN"/*
export PATH="$BIN:$PATH"

# the fake deploy.sh: --build-only makes a release (manifest holds the head it "built"), --cutover switches current and records a restart
cat > "$T/deploy-fake.sh" <<'EOF'
#!/usr/bin/env bash
echo "deploy-fake $*" >> "$FAKE_STATE/deploy.log"
R="$MUD_DEPLOY_ROOT/releases"
if [ "$1" = "--cutover" ]; then
  [ -f "$FAKE_STATE/cutover-fails" ] && { echo "cutover failed" >&2; exit 1; }
  ln -sfn "$R/$2" "$MUD_DEPLOY_ROOT/current"
  [ -x "$FAKE_STATE/on-switch" ] && "$FAKE_STATE/on-switch" "$2"
  echo "current -> $R/$2"; exit 0
fi
[ -f "$FAKE_STATE/build-fails" ] && { echo "dotnet: error CS0001" >&2; exit 1; }
[ -f "$FAKE_STATE/deploy-busy" ] && { echo "deploy: another deploy is running" >&2; exit 75; }
comp=""; while [ $# -gt 0 ]; do [ "$1" = "--component" ] && comp="$2"; shift; done
sha="$(git -C "$MUD_REPO_URL" rev-parse HEAD)"
id="20261129-120000-${sha:0:10}"
mkdir -p "$R/$id"; : > "$R/$id/MUD.Main.dll"
echo "hermes ${sha:0:10}" > "$R/$id/RELEASE"
printf '{"schema":1,"release":"%s","components":{"core":{"commit":"%s"},"web":{"commit":"%s"}}}\n' "$id" "$sha" "$sha" > "$R/$id/manifest.json"
echo "BUILT_RELEASE $id"; exit 0
EOF
chmod +x "$T/deploy-fake.sh"
export MUD_DEPLOY_SCRIPT="$T/deploy-fake.sh" MUD_UPDATE_WAIT=0 MUD_UPDATE_POLL=0.2 MUD_UPDATE_HEALTH_TIMEOUT=2

# a fake core socket so the "core accepts a connection" health check can pass
RUN="$T/run"; mkdir -p "$RUN"
export MUD_RUN_DIRECTORY="$RUN"
python3 -I - "$RUN/frontends.sock" <<'EOF' &
import os, socket, sys
p = sys.argv[1]
s = socket.socket(socket.AF_UNIX); s.bind(p); s.listen(8)
while True:
    c, _ = s.accept(); c.close()
EOF
PIDS+=("$!")
# telnet listener
PORT="$(python3 -c 'import socket; s=socket.socket(); s.bind(("127.0.0.1",0)); print(s.getsockname()[1]); s.close()')"
python3 -I - "$PORT" <<'EOF' &
import socket, sys
srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
srv.bind(("127.0.0.1", int(sys.argv[1]))); srv.listen(8)
while True:
    c, _ = srv.accept()
    try: c.sendall(b"Welcome to Planar Realms\r\n")
    except OSError: pass
    c.close()
EOF
PIDS+=("$!")
sleep 0.6
export MUD_HEALTH_TELNET_PORT="$PORT"
sleep 300 & ALIVE=$!; PIDS+=("$ALIVE")     # a process that "is" core / web

OLD="20260101-000000-aaaaaaaaaa"
newroot() { # <name> <deployed commit> <running commit>: fresh deploy root whose current release holds <deployed> and whose core+web "run" <running>
    ROOT="$T/root-$1"; rm -rf "$ROOT"; mkdir -p "$ROOT/releases/$OLD" "$ROOT/running"
    : > "$ROOT/releases/$OLD/MUD.Main.dll"; echo "hermes ${2:0:10}" > "$ROOT/releases/$OLD/RELEASE"
    printf '{"schema":1,"release":"%s","components":{"core":{"commit":"%s"},"web":{"commit":"%s"}}}\n' "$OLD" "$2" "$2" > "$ROOT/releases/$OLD/manifest.json"
    ln -sfn "$ROOT/releases/$OLD" "$ROOT/current"
    for c in core web; do printf '{"component":"%s","commit":"%s","pid":%s,"release":"%s"}\n' "$c" "$3" "$ALIVE" "$OLD" > "$ROOT/running/$c.json"; done
    export MUD_DEPLOY_ROOT="$ROOT"
    rm -f "$FAKE_STATE"/inactive-* "$FAKE_STATE"/{restart-fails,login-code,systemctl.log,deploy.log,build-fails,deploy-busy,cutover-fails,on-restart,on-switch}
}
# What a switch does to the "running" record: the restarted process writes the commit of the release current now points at.
write_running_on_switch() { # <component record names...>
    cat > "$FAKE_STATE/on-switch" <<EOS
#!/usr/bin/env bash
sha="\$(git -C "$REMOTE" rev-parse HEAD)"
for c in $*; do printf '{"component":"%s","commit":"%s","pid":%s,"release":"%s"}\n' "\$c" "\$sha" "$ALIVE" "\$1" > "$MUD_DEPLOY_ROOT/running/\$c.json"; done
EOS
    chmod +x "$FAKE_STATE/on-switch"
}
field() { python3 -I -c 'import json,sys; d=json.load(open(sys.argv[1])); v=d[sys.argv[2]]; print(json.dumps(v) if isinstance(v,(list,dict)) else v)' "$ROOT/update-status.json" "$1"; }
opfield() { python3 -I -c 'import json,sys; ops=json.load(open(sys.argv[1]))["operations"]; k=sys.argv[2]; print(",".join(o["state"] for o in ops if o["kind"]==k))' "$ROOT/operations.json" "$1"; }
run() { "$SCRIPTS/update-run.sh" "$@" >/dev/null 2>&1; }

echo "== arguments"
newroot args "$C1" "$C1"
for bad in "bogus" "core;ls" "-x" "../web" "CORE"; do run hermes 20261129-120000 "$bad" 30; eq "bad component '$bad' refused with 64" "$?" 64; done
for bad in 0 301 abc "" "-5" 1000; do run hermes 20261129-120000 core "$bad"; eq "bad countdown '$bad' refused with 64" "$?" 64; done
check "nothing was written for refused arguments" test ! -e "$ROOT/update-status.json"

echo "== check: head equals deployed AND running -> up_to_date, nothing built, nothing restarted"
newroot upd "$C2" "$C2"
run hermes 20261129-120001 core 10; eq "exit 0" "$?" 0
eq "state up_to_date" "$(field state)" up_to_date
check "result says Already up to date at <sha>" bash -c "[ \"\$(python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"resultMessage\"])')\" = 'Already up to date at ${C2:0:10}' ]"
check "deploy.sh was never called" test ! -s "$FAKE_STATE/deploy.log"
check "nothing was restarted" bash -c "! grep -q restart '$FAKE_STATE/systemctl.log' 2>/dev/null"
eq "operations record: check up_to_date" "$(opfield check)" up_to_date
eq "status file mode 600" "$(stat -c %a "$ROOT/update-status.json")" 600
run hermes 20261129-120002 web 10; eq "web: up_to_date too" "$(field state)" up_to_date

echo "== check: deployed != running -> no build, straight to the restart"
newroot dnr "$C2" "$C1"
write_running_on_switch core
# restarting writes the record itself (no switch happens: current already holds the head)
cat > "$FAKE_STATE/on-restart" <<EOS
#!/usr/bin/env bash
case "\$1" in planar-realms) printf '{"component":"core","commit":"$C2","pid":$ALIVE,"release":"x"}\n' > "$ROOT/running/core.json" ;; esac
EOS
chmod +x "$FAKE_STATE/on-restart"
rm -f "$FAKE_STATE/on-switch"
run hermes 20261129-120003 core 1; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
check "the build was skipped (deploy.sh not called)" test ! -s "$FAKE_STATE/deploy.log"
check "the log says it skipped the build" grep -q "skipping the build" "$ROOT/update-logs/20261129-120003.log"
check "planar-realms and telnet were restarted" bash -c "grep -q 'restart planar-realms$' '$FAKE_STATE/systemctl.log' && grep -q 'restart planar-realms-telnet' '$FAKE_STATE/systemctl.log'"
check "web was not restarted" bash -c "! grep -q 'restart planar-realms-web' '$FAKE_STATE/systemctl.log'"

echo "== web: build-only, cutover, health; only the web unit restarts"
newroot web "$C1" "$C1"
write_running_on_switch web
run hermes 20261129-120004 web 30; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
eq "component recorded" "$(field component)" web
eq "target commit is the head" "$(field targetCommit)" "$C2"
check "deploy.sh --component web --build-only was used" grep -q -- "hermes --component web --build-only" "$FAKE_STATE/deploy.log"
check "then --cutover of the built release" grep -q -- "--cutover 20261129-120000-${C2:0:10}" "$FAKE_STATE/deploy.log"
check "current moved to the new release" test "$(basename "$(readlink -f "$ROOT/current")")" = "20261129-120000-${C2:0:10}"
check "only the web unit was restarted by the wrapper (the fake deploy restarts nothing)" bash -c "! grep -q 'restart' '$FAKE_STATE/systemctl.log'"
check "no countdown for the website" bash -c "! grep -q 'countdown' '$ROOT/update-logs/20261129-120004.log'"
eq "operations: check, build outcome, health ok" "$(opfield health)" ok

echo "== build failure leaves everything as it was"
newroot bf "$C1" "$C1"; touch "$FAKE_STATE/build-fails"
run hermes 20261129-120005 core 10; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed
check "problem says nothing was changed" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'Nothing was changed'"
check "current untouched" test "$(basename "$(readlink -f "$ROOT/current")")" = "$OLD"
check "no cutover attempted" bash -c "! grep -q -- '--cutover' '$FAKE_STATE/deploy.log'"
check "no countdown started" bash -c "! grep -q 'countdown of' '$ROOT/update-logs/20261129-120005.log'"
check "the build output is in the log" grep -q "error CS0001" "$ROOT/update-logs/20261129-120005.log"

echo "== a busy deploy lock is reported, nothing changed"
newroot busy "$C1" "$C1"; touch "$FAKE_STATE/deploy-busy"
run hermes 20261129-120006 web 10; eq "exit 1" "$?" 1
check "problem says another deploy is running" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'Another deploy is running'"

echo "== core: countdown, then cutover only after the countdown"
newroot cd "$C1" "$C1"
write_running_on_switch core
S=$(date +%s)
run hermes 20261129-120007 core 3; eq "exit 0" "$?" 0
E=$(date +%s)
eq "state ok" "$(field state)" ok
check "the countdown took at least its length" test "$((E - S))" -ge 3
check "the log has the countdown before the cutover" bash -c "grep -n 'countdown\\|cutover' '$ROOT/update-logs/20261129-120007.log' | head -4 | grep -q countdown"
check "countdown line precedes the --cutover call" bash -c "
  a=\$(grep -n 'countdown of 3 s started' '$ROOT/update-logs/20261129-120007.log' | head -1 | cut -d: -f1)
  b=\$(grep -n 'deploy.sh --cutover exited' '$ROOT/update-logs/20261129-120007.log' | head -1 | cut -d: -f1)
  [ -n \"\$a\" ] && [ -n \"\$b\" ] && [ \"\$a\" -lt \"\$b\" ]"
eq "operations: countdown ok" "$(opfield countdown)" ok

echo "== the status file shows the countdown while it counts"
newroot cs "$C1" "$C1"
write_running_on_switch core
"$SCRIPTS/update-run.sh" hermes 20261129-120008 core 6 >/dev/null 2>&1 &
RP=$!; PIDS+=("$RP")
for i in $(seq 1 40); do sleep 0.25; [ "$(field phase 2>/dev/null)" = countdown ] && break; done
eq "phase countdown" "$(field phase)" countdown
eq "state running" "$(field state)" running
eq "countdown length" "$(field countdownSeconds)" 6
check "countdown end time is an ISO UTC time" bash -c "python3 -I -c 'import json,re;print(json.load(open(\"$ROOT/update-status.json\"))[\"countdownEndsAt\"])' | grep -Eq '^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9:]{8}Z$'"
check "current not switched during the countdown" test "$(basename "$(readlink -f "$ROOT/current")")" = "$OLD"
check "no cutover during the countdown" bash -c "! grep -q -- '--cutover' '$FAKE_STATE/deploy.log'"
wait "$RP"

echo "== abort during the countdown: cancelled, built but not switched"
newroot ab "$C1" "$C1"
write_running_on_switch core
"$SCRIPTS/update-run.sh" hermes 20261129-120009 core 20 >/dev/null 2>&1 &
RP=$!; PIDS+=("$RP")
for i in $(seq 1 60); do sleep 0.25; [ "$(field phase 2>/dev/null)" = countdown ] && break; done
printf 'planar-realms-update-20261129-120009\n' > "$ROOT/update-abort"
S=$(date +%s); wait "$RP"; rc=$?; E=$(date +%s)
eq "exit 0" "$rc" 0
check "it stopped long before the countdown ended" test "$((E - S))" -lt 8
eq "state cancelled" "$(field state)" cancelled
check "result says the release is built but not switched" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"resultMessage\"])' | grep -q 'built but not switched'"
check "current untouched" test "$(basename "$(readlink -f "$ROOT/current")")" = "$OLD"
check "no cutover" bash -c "! grep -q -- '--cutover' '$FAKE_STATE/deploy.log'"
check "the built release folder is kept" test -d "$ROOT/releases/20261129-120000-${C2:0:10}"
check "the marker was removed" test ! -e "$ROOT/update-abort"
eq "operations: countdown cancelled" "$(opfield countdown)" cancelled

echo "== an abort marker naming another unit is ignored"
newroot ab2 "$C1" "$C1"
write_running_on_switch core
printf 'planar-realms-update-20200101-000000\n' > "$ROOT/update-abort"
run hermes 20261129-120010 core 2; eq "exit 0 (a stale marker did not cancel)" "$?" 0
eq "state ok" "$(field state)" ok

echo "== health failures: failed with the problems and the rollback command, no rollback"
newroot hf "$C1" "$C1"
write_running_on_switch core
touch "$FAKE_STATE/inactive-planar-realms-telnet"
run hermes 20261129-120011 core 1; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed
check "problem names the inactive unit" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'planar-realms-telnet is inactive'"
check "the rollback command is shown" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'deploy.sh --rollback'"
check "the wrapper did not roll back (current is the new release)" test "$(basename "$(readlink -f "$ROOT/current")")" = "20261129-120000-${C2:0:10}"
check "no rollback call was made" bash -c "! grep -q -- '--rollback' '$FAKE_STATE/deploy.log'"
eq "operations: health failed" "$(opfield health)" failed

newroot hf2 "$C1" "$C1"          # the new process never writes its running record with the target commit
run hermes 20261129-120012 web 10; eq "web: exit 1 when the running record does not hold the new commit" "$?" 1
check "problem says running/web.json does not hold the commit" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'running/web.json does not hold'"

newroot hf3 "$C1" "$C1"
write_running_on_switch web; printf 503 > "$FAKE_STATE/login-code"
run hermes 20261129-120013 web 10; eq "web: /login 503 fails the update" "$?" 1
check "problem reports the 503" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q '503'"

echo "== the switch fails: failed, the previous release is what deploy.sh left"
newroot cf "$C1" "$C1"; touch "$FAKE_STATE/cutover-fails"
run hermes 20261129-120014 web 10; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed
check "problem says the switch failed" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'The switch failed'"

echo "== the branch cannot be read"
newroot nb "$C1" "$C1"
MUD_REPO_URL="$T/does-not-exist" run hermes 20261129-120015 core 10; eq "exit 1" "$?" 1
check "problem says the branch could not be read" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'could not be read'"
check "nothing was built" test ! -s "$FAKE_STATE/deploy.log"
newroot nb2 "$C1" "$C1"
run nosuchbranch 20261129-120016 core 10; eq "a branch the remote does not have: exit 1" "$?" 1

echo "== lock: a second operation is refused"
newroot lock "$C1" "$C1"
( exec 8>"$ROOT/update.lock"; flock -n 8 && sleep 3 ) &
HOLD=$!; sleep 0.4
run hermes 20261129-120017 web 10; eq "exit 75 while update.lock is held" "$?" 75
check "status untouched by the refused run" test ! -e "$ROOT/update-status.json"
wait "$HOLD"

echo "== killed during the countdown: the state does not stay running"
newroot kill "$C1" "$C1"
"$SCRIPTS/update-run.sh" hermes 20261129-120018 core 30 >/dev/null 2>&1 &
RP=$!; PIDS+=("$RP")
for i in $(seq 1 60); do sleep 0.25; [ "$(field phase 2>/dev/null)" = countdown ] && break; done
kill -TERM "$RP"; wait "$RP" 2>/dev/null
eq "state failed after SIGTERM" "$(field state)" failed
check "interrupted problem recorded" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q interrupted"
eq "operations: countdown failed (not left running)" "$(opfield countdown)" failed

echo "== the wrapper never reads credentials or uses sudo"
check "no mongo.env / sudo / eval in the wrapper code" bash -c "! grep -v '^ *#' '$SCRIPTS/update-run.sh' | grep -Eq 'mongo|sudo|eval '"

echo
echo "update-component-test: $PASSES passed, $FAILS failed"
[ "$FAILS" -eq 0 ]
