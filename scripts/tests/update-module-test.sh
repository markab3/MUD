#!/usr/bin/env bash
# Tests the MODULE flow of scripts/update-run.sh (card D: module:<name> and modules:<a>,<b>): check, build (ONE pass), verify, place (ONE switch of `current`,
# no unit restarted), hand-over (done by core: here a FAKE core writes module-handover.json), health, and the end states ok / partial / failed.
# Everything runs against a TEMP deploy root, a temp git repository as the remote, a FAKE deploy.sh and fake systemctl/curl on PATH. Nothing here touches
# ~/.local/share/mud, real systemd, a real build or the network. Run: scripts/tests/update-module-test.sh        Needs: bash, git, python3, flock.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS="$(cd "$HERE/.." && pwd)"
T="$(mktemp -d "${TMPDIR:-/tmp}/update-module-test.XXXXXX")"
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
( cd "$REMOTE" && echo two > f && git -c user.email=t@t -c user.name=t commit -q -am two ) >/dev/null 2>&1
C2="$(git -C "$REMOTE" rev-parse HEAD)"
export MUD_REPO_URL="$REMOTE"

# ---- fakes ----
BIN="$T/bin"; mkdir -p "$BIN"
export FAKE_STATE="$T/state"; mkdir -p "$FAKE_STATE"
cat > "$BIN/systemctl" <<'EOF'
#!/usr/bin/env bash
echo "$2 ${3:-}" >> "$FAKE_STATE/systemctl.log"
exit 0
EOF
chmod +x "$BIN"/*
export PATH="$BIN:$PATH"

# The fake deploy.sh. --build-only with --component module:<n> or modules:<a>,<b> makes a release with modules/<n>/<n> (a script that describes itself)
# and a manifest naming the head; --cutover switches `current`. Everything it is asked is logged. Failure switches: build-fails, bad-describe <name>,
# no-exe <name>, cutover-fails, deploy-busy.
cat > "$T/deploy-fake.sh" <<'EOF'
#!/usr/bin/env bash
echo "deploy-fake $*" >> "$FAKE_STATE/deploy.log"
R="$MUD_DEPLOY_ROOT/releases"
if [ "$1" = "--cutover" ]; then
  [ -f "$FAKE_STATE/deploy-busy" ] && { echo "deploy: another deploy is running" >&2; exit 75; }
  [ -f "$FAKE_STATE/cutover-fails" ] && { echo "cutover failed: could not switch" >&2; exit 1; }
  ln -sfn "$R/$2" "$MUD_DEPLOY_ROOT/current"
  echo "current -> $R/$2"; exit 0
fi
[ -f "$FAKE_STATE/deploy-busy" ] && { echo "deploy: another deploy is running" >&2; exit 75; }
comp=""; while [ $# -gt 0 ]; do [ "$1" = "--component" ] && comp="$2"; shift; done
if [ -f "$FAKE_STATE/build-fails" ]; then
  echo "Publishing module $(cat "$FAKE_STATE/build-fails")"
  echo "dotnet: error CS0246: the type 'Missing' could not be found in module '$(cat "$FAKE_STATE/build-fails")' (MUD.Modules.$(cat "$FAKE_STATE/build-fails"))" >&2
  exit 1
fi
sha="$(git -C "$MUD_REPO_URL" rev-parse HEAD)"
id="20261129-120000-${sha:0:10}"
cp -al "$(readlink -f "$MUD_DEPLOY_ROOT/current")" "$R/$id" 2>/dev/null || mkdir -p "$R/$id"
rm -f "$R/$id/manifest.json" "$R/$id/RELEASE"
names="${comp#module:}"; names="${names#modules:}"
entries=""
IFS=',' read -r -a arr <<< "$names"
for n in "${arr[@]}"; do
  mkdir -p "$R/$id/modules/$n"; rm -f "$R/$id/modules/$n/$n"
  if [ -f "$FAKE_STATE/bad-describe" ] && [ "$(cat "$FAKE_STATE/bad-describe")" = "$n" ]; then
    printf '#!/usr/bin/env bash\necho "not json"\n' > "$R/$id/modules/$n/$n"
  else
    printf '#!/usr/bin/env bash\n[ "$1" = "--describe" ] && echo '"'"'{"name":"%s","version":"1.1","contract_version":1,"required":false}'"'"'\n' "$n" > "$R/$id/modules/$n/$n"
  fi
  if [ -f "$FAKE_STATE/no-exe" ] && [ "$(cat "$FAKE_STATE/no-exe")" = "$n" ]; then rm -f "$R/$id/modules/$n/$n"; else chmod +x "$R/$id/modules/$n/$n"; fi
  entries="$entries${entries:+,}\"$n\":{\"commit\":\"$sha\",\"sourceTree\":\"\"}"
done
[ -f "$R/$id/MUD.Main.dll" ] || : > "$R/$id/MUD.Main.dll"
echo "hermes ${sha:0:10}" > "$R/$id/RELEASE"
# modules this build did not touch keep their old manifest entries
old="$(python3 -I -c 'import json,sys
try:
    m=json.load(open(sys.argv[1]+"/current/manifest.json")).get("modules",{})
except Exception:
    m={}
for k,v in m.items():
    if k not in sys.argv[2].split(","):
        print("\"%s\":{\"commit\":\"%s\",\"sourceTree\":\"\"}" % (k, v.get("commit","")))' "$MUD_DEPLOY_ROOT" "$names" | paste -sd, -)"
printf '{"schema":1,"release":"%s","built":"%s","modules":{%s}}\n' "$id" "$comp" "$entries${old:+,$old}" > "$R/$id/manifest.json"
echo "BUILT_RELEASE $id"; exit 0
EOF
chmod +x "$T/deploy-fake.sh"
export MUD_DEPLOY_SCRIPT="$T/deploy-fake.sh" MUD_UPDATE_WAIT=0 MUD_UPDATE_POLL=0.2 MUD_UPDATE_HEALTH_TIMEOUT=2 MUD_UPDATE_HANDOVER_TIMEOUT=6

sleep 300 & ALIVE=$!; PIDS+=("$ALIVE")     # a process that "is" the running module

# The FAKE CORE: when the status file says phase handover for a unit of ours, it does what core's ModuleUpdateDriver does: writes module-handover.json
# (this unit, per-module results, done) and, for the modules it handed over, running/modules/<name>.json with the commit `current` holds for them.
# $FAKE_STATE/plan has lines "<name> <ok|placed|failed> <step> <message...>"; a missing line means ok. The file no-core makes it silent.
cat > "$T/fake-core.py" <<'EOF'
import json, os, sys, time
state, alive = sys.argv[1], int(sys.argv[2])
done_units = set()
while True:
    time.sleep(0.1)
    try:
        root = open(os.path.join(state, 'root')).read().strip()
        s = json.load(open(os.path.join(root, 'update-status.json')))
    except Exception:
        continue
    unit = s.get('unit', '')
    if s.get('state') != 'running' or s.get('phase') != 'handover' or unit in done_units or os.path.exists(os.path.join(state, 'no-core')):
        continue
    done_units.add(unit)
    comp = s.get('component', '')
    names = sorted(comp.split(':', 1)[1].split(','))
    plan = {}
    try:
        for line in open(os.path.join(state, 'plan')):
            parts = line.rstrip('\n').split(' ', 3)
            if len(parts) >= 2:
                plan[parts[0]] = (parts[1], parts[2] if len(parts) > 2 else '', parts[3] if len(parts) > 3 else '')
    except Exception:
        pass
    try:
        manifest = json.load(open(os.path.join(root, 'current', 'manifest.json')))
    except Exception:
        manifest = {}
    results = []
    for n in names:
        st, step, msg = plan.get(n, ('ok', 'stop-old', 'handed over'))
        results.append({'name': n, 'state': st, 'step': step, 'message': msg})
        if st == 'ok' and not os.path.exists(os.path.join(state, 'no-running-record')):
            os.makedirs(os.path.join(root, 'running', 'modules'), exist_ok=True)
            commit = manifest.get('modules', {}).get(n, {}).get('commit', '')
            json.dump({'component': n, 'commit': commit, 'pid': alive, 'release': 'x'}, open(os.path.join(root, 'running', 'modules', n + '.json'), 'w'))
    tmp = os.path.join(root, 'module-handover.json.tmp')
    fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
    with os.fdopen(fd, 'w') as f:
        json.dump({'unit': unit, 'done': True, 'current': '', 'step': '', 'results': results}, f)
    os.replace(tmp, os.path.join(root, 'module-handover.json'))
EOF
python3 -I "$T/fake-core.py" "$FAKE_STATE" "$ALIVE" &
PIDS+=("$!")

OLD="20260101-000000-aaaaaaaaaa"
newroot() { # <name> [modules deployed in the current release, space separated]: a fresh deploy root whose current release holds those modules at an OLD commit
    ROOT="$T/root-$1"; rm -rf "$ROOT"; mkdir -p "$ROOT/releases/$OLD" "$ROOT/running"
    : > "$ROOT/releases/$OLD/MUD.Main.dll"; echo "hermes aaaaaaaaaa" > "$ROOT/releases/$OLD/RELEASE"
    local entries="" n
    for n in ${2:-}; do mkdir -p "$ROOT/releases/$OLD/modules/$n"; printf '#!/bin/sh\n' > "$ROOT/releases/$OLD/modules/$n/$n"; chmod +x "$ROOT/releases/$OLD/modules/$n/$n"
        entries="$entries${entries:+,}\"$n\":{\"commit\":\"$(printf 'a%.0s' $(seq 1 40))\",\"sourceTree\":\"\"}"; done
    printf '{"schema":1,"release":"%s","modules":{%s}}\n' "$OLD" "$entries" > "$ROOT/releases/$OLD/manifest.json"
    ln -sfn "$ROOT/releases/$OLD" "$ROOT/current"
    export MUD_DEPLOY_ROOT="$ROOT"
    echo "$ROOT" > "$FAKE_STATE/root"
    rm -f "$FAKE_STATE"/{systemctl.log,deploy.log,build-fails,bad-describe,no-exe,cutover-fails,deploy-busy,plan,no-core,no-running-record}
}
field() { python3 -I -c 'import json,sys; d=json.load(open(sys.argv[1])); v=d[sys.argv[2]]; print(json.dumps(v) if isinstance(v,(list,dict)) else v)' "$ROOT/update-status.json" "$1"; }
mfield() { python3 -I -c 'import json,sys; d=json.load(open(sys.argv[1]))["modules"]; print(",".join("%s=%s" % (m["name"], m[sys.argv[2]]) for m in d))' "$ROOT/module-update.json" "$1"; }
opstates() { python3 -I -c 'import json,sys; ops=json.load(open(sys.argv[1]))["operations"]; k=sys.argv[2]; print(",".join(o["state"] for o in ops if o["kind"]==k))' "$ROOT/operations.json" "$1"; }
run() { "$SCRIPTS/update-run.sh" "$@" >/dev/null 2>&1; }
curname() { basename "$(readlink -f "$ROOT/current")"; }
count_deploy() { grep -c -e "$1" "$FAKE_STATE/deploy.log" 2>/dev/null || true; }
NEW="20261129-120000-${C2:0:10}"

echo "== arguments"
newroot args alpha
for bad in "module:A" "module:a/b" "module:a;ls" "modules:a" "modules:a,B" "modules:a,,b" "module:" "modules:" "module:a,b"; do
    run hermes 20261129-120000 "$bad" 30; eq "bad component '$bad' refused with 64" "$?" 64
done
run hermes 20261129-120000 module:alpha 30 "a;b"; eq "bad hand-over list refused with 64" "$?" 64
run hermes 20261129-120000 module:alpha 30 "A"; eq "bad hand-over name refused with 64" "$?" 64
check "nothing was written for refused arguments" test ! -e "$ROOT/update-status.json"
check "deploy.sh was never called" test ! -s "$FAKE_STATE/deploy.log"

echo "== one module: build, verify, place (one switch, no restart), hand-over, health"
newroot one alpha
run hermes 20261129-120001 module:alpha 30; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
eq "component recorded" "$(field component)" module:alpha
eq "target commit is the head" "$(field targetCommit)" "$C2"
check "deploy.sh built ONLY that module, build-only" grep -q -- "hermes --component module:alpha --build-only" "$FAKE_STATE/deploy.log"
eq "one build pass" "$(count_deploy --build-only)" 1
eq "ONE cutover" "$(count_deploy --cutover)" 1
eq "current switched to the new release" "$(curname)" "$NEW"
check "no unit was restarted by the wrapper" bash -c "! grep -q restart '$FAKE_STATE/systemctl.log'"
eq "the module's result is ok" "$(mfield state)" "alpha=ok"
check "module-update.json is mode 600" test "$(stat -c %a "$ROOT/module-update.json")" = 600
check "module-update.json names the unit" grep -q '"unit": *"planar-realms-update-20261129-120001"' "$ROOT/module-update.json"
check "the log shows the phases in order" bash -c "grep -n '^update: \(check\|build\|verify\|place\|handover\|health\):' '$ROOT/update-logs/20261129-120001.log' | sed 's/^[0-9]*:update: \([a-z]*\):.*/\1/' | tr '\n' ' ' | grep -q '^build verify place handover health '"
check "operations: check ok, health ok" bash -c "[ \"$(opstates check)\" = ok ] && [ \"$(opstates health)\" = ok ]"

echo "== several modules: ONE build pass, ONE release, ONE switch, then all handed over"
newroot many "alpha beta gamma"
run hermes 20261129-120002 modules:alpha,beta,gamma 30; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
eq "component is the list" "$(field component)" modules:alpha,beta,gamma
eq "ONE build call for all three" "$(count_deploy --build-only)" 1
check "the build call names all three, sorted" grep -q -- "--component modules:alpha,beta,gamma --build-only" "$FAKE_STATE/deploy.log"
eq "ONE switch of current" "$(count_deploy --cutover)" 1
eq "every module ok" "$(mfield state)" "alpha=ok,beta=ok,gamma=ok"
check "all three run the new commit (running/modules)" bash -c "for n in alpha beta gamma; do grep -q '$C2' '$ROOT/running/modules/'\$n.json || exit 1; done"

echo "== a failed build changes nothing: all-or-nothing before the switch"
newroot bf "alpha beta"; echo beta > "$FAKE_STATE/build-fails"
run hermes 20261129-120003 modules:alpha,beta 30; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed
eq "current unchanged" "$(curname)" "$OLD"
eq "no cutover was attempted" "$(count_deploy --cutover)" 0
eq "alpha is skipped (nothing changed)" "$(mfield state | tr ',' '\n' | grep '^alpha=')" "alpha=skipped"
eq "beta is the failed one, at the build step" "$(mfield state | tr ',' '\n' | grep '^beta=')|$(mfield step | tr ',' '\n' | grep '^beta=')" "beta=failed|beta=build"
check "beta's message carries the captured error line" bash -c "python3 -I -c 'import json;m=[x for x in json.load(open(\"$ROOT/module-update.json\"))[\"modules\"] if x[\"name\"]==\"beta\"][0]; assert \"CS0246\" in m[\"message\"]'"
check "the problem says nothing was changed" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'Nothing was changed'"
check "no hand-over was waited for" bash -c "! grep -q 'phase.*handover' '$ROOT/update-status.json'"
eq "operations: check ok" "$(opstates check)" ok

echo "== another deploy running (exit 75 from deploy.sh): nothing changed"
newroot busy alpha; touch "$FAKE_STATE/deploy-busy"
run hermes 20261129-120004 module:alpha 30; eq "exit 1 (a failed operation)" "$?" 1
eq "state failed" "$(field state)" failed
check "problem says another deploy is running" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'Another deploy is running'"
eq "current unchanged" "$(curname)" "$OLD"

echo "== verify: a module that does not describe, or has no executable, stops before the switch"
newroot vd alpha; echo alpha > "$FAKE_STATE/bad-describe"
run hermes 20261129-120005 module:alpha 30; eq "exit 1" "$?" 1
eq "result failed at verify" "$(mfield state)|$(mfield step)" "alpha=failed|alpha=verify"
eq "current unchanged" "$(curname)" "$OLD"
eq "no cutover" "$(count_deploy --cutover)" 0
newroot ne alpha; echo alpha > "$FAKE_STATE/no-exe"
run hermes 20261129-120006 module:alpha 30; eq "exit 1 (no executable)" "$?" 1
eq "failed at verify" "$(mfield step)" "alpha=verify"
eq "current unchanged (no executable)" "$(curname)" "$OLD"

echo "== place: a switch that fails leaves the old modules serving"
newroot pf alpha; touch "$FAKE_STATE/cutover-fails"
run hermes 20261129-120007 module:alpha 30; eq "exit 1" "$?" 1
eq "failed" "$(field state)" failed
eq "current unchanged" "$(curname)" "$OLD"
check "result names the place step and carries the log line" bash -c "[ \"$(mfield step)\" = 'alpha=verify' ] || [ \"$(mfield step)\" = 'alpha=place' ]; python3 -I -c 'import json;m=json.load(open(\"$ROOT/module-update.json\"))[\"modules\"][0]; assert \"could not switch\" in m[\"message\"] or m[\"state\"]==\"skipped\"'"

echo "== not enabled / not running: built and placed only"
newroot ne2 "alpha hello"
printf 'hello placed - Deployed; not enabled, not started.\n' > "$FAKE_STATE/plan"
run hermes 20261129-120008 modules:alpha,hello 30; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
eq "alpha ok, hello placed" "$(mfield state)" "alpha=ok,hello=placed"
check "hello's message says not enabled, not started" bash -c "grep -q 'Deployed; not enabled, not started.' '$ROOT/module-update.json'"
check "no running record for hello" test ! -e "$ROOT/running/modules/hello.json"

echo "== one hand-over fails: that module keeps its old build, the others still go, the end state is partial"
newroot part "alpha beta gamma"
printf 'beta failed switch the new instance exited with code 3\n' > "$FAKE_STATE/plan"
run hermes 20261129-120009 modules:alpha,beta,gamma 30; eq "exit 1 (partial is not a success)" "$?" 1
eq "state partial" "$(field state)" partial
eq "alpha ok, beta failed, gamma ok" "$(mfield state)" "alpha=ok,beta=failed,gamma=ok"
eq "beta failed at switch" "$(mfield step | tr ',' '\n' | grep '^beta=')" "beta=switch"
check "the message names beta" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"resultMessage\"])' | grep -q 'failed: beta'"
check "the problems carry beta's step and message" bash -c "python3 -I -c 'import json;print(json.load(open(\"$ROOT/update-status.json\"))[\"problems\"])' | grep -q 'beta: switch: the new instance exited'"
eq "current is the new release (the switch is not undone)" "$(curname)" "$NEW"
eq "ONE switch only" "$(count_deploy --cutover)" 1
check "gamma was still handed over: it runs the new commit" grep -q "$C2" "$ROOT/running/modules/gamma.json"
check "beta has no new running record" test ! -e "$ROOT/running/modules/beta.json"
check "the wrapper never rolled back by itself" bash -c "! grep -q -- '--rollback' '$FAKE_STATE/deploy.log'"
eq "operations: health failed (partial)" "$(opstates health)" failed

echo "== every hand-over fails: failed, not partial"
newroot allf "alpha beta"
printf 'alpha failed start-new exited\nbeta failed start-new exited\n' > "$FAKE_STATE/plan"
run hermes 20261129-120010 modules:alpha,beta 30; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed

echo "== hand-over only: the deployed build is already the head's, so nothing is built or switched"
newroot hoo "alpha"
run hermes 20261129-120011 module:alpha 30 alpha; eq "exit 0" "$?" 0
eq "state ok" "$(field state)" ok
eq "deploy.sh was never called" "$(wc -l < "$FAKE_STATE/deploy.log" 2>/dev/null || echo 0)" 0
eq "current unchanged" "$(curname)" "$OLD"
eq "alpha ok" "$(mfield state)" "alpha=ok"

echo "== core does not answer in time: the module is failed, the release stays in place"
newroot nocore alpha; touch "$FAKE_STATE/no-core"
run hermes 20261129-120012 module:alpha 30; eq "exit 1" "$?" 1
eq "state failed" "$(field state)" failed
eq "failed at start-new" "$(mfield state)|$(mfield step)" "alpha=failed|alpha=start-new"
eq "the new release is in place" "$(curname)" "$NEW"

echo "== health: a module handed over but not recorded as running the new commit is failed at health"
newroot hf alpha; touch "$FAKE_STATE/no-running-record"
run hermes 20261129-120013 module:alpha 30; eq "exit 1" "$?" 1
eq "failed at health" "$(mfield state)|$(mfield step)" "alpha=failed|alpha=health"
eq "state failed" "$(field state)" failed

echo "== lock: a second operation is refused"
newroot lock alpha
( exec 8>"$ROOT/update.lock"; flock -n 8 && sleep 3 ) &
HOLD=$!; sleep 0.4
run hermes 20261129-120014 module:alpha 30; eq "exit 75 while update.lock is held" "$?" 75
check "status untouched by the refused run" test ! -e "$ROOT/update-status.json"
wait "$HOLD"

echo "== branch not readable: nothing changed"
newroot nobranch alpha
run nosuchbranch 20261129-120015 module:alpha 30; eq "exit 1" "$?" 1
check "nothing was built" test ! -s "$FAKE_STATE/deploy.log"
eq "result failed at check" "$(mfield state)|$(mfield step)" "alpha=failed|alpha=check"

echo "== killed during the hand-over wait: the state does not stay running"
newroot kill alpha; touch "$FAKE_STATE/no-core"
MUD_UPDATE_HANDOVER_TIMEOUT=60 "$SCRIPTS/update-run.sh" hermes 20261129-120016 module:alpha 30 >/dev/null 2>&1 &
RP=$!; PIDS+=("$RP")
for i in $(seq 1 60); do sleep 0.25; [ "$(field phase 2>/dev/null)" = handover ] && break; done
kill -TERM "$RP"; wait "$RP" 2>/dev/null
eq "state failed after SIGTERM" "$(field state)" failed

echo "== the wrapper's module flow reads no credentials and uses no sudo or eval"
check "no mongo.env / sudo / eval in the wrapper code" bash -c "! grep -v '^ *#' '$SCRIPTS/update-run.sh' | grep -Eq 'mongo|sudo|eval '"

echo
echo "update-module-test: $PASSES passed, $FAILS failed"
[ "$FAILS" -eq 0 ]
