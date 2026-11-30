#!/usr/bin/env bash
# Runs ONE website-triggered update inside its own transient systemd user unit (started by core with systemd-run, see
# specs/DEPLOYMENT.md "Updating from the website"). Not meant to be run by hand, but it is safe to: it takes a lock.
#
# Usage: scripts/update-run.sh <ref> <stamp> [<component> <countdown seconds>]
#   ref        a branch name (strict pattern; the effective branch core read from its settings, never a request field)
#   stamp      UTC time stamp yyyymmdd-HHMMSS, also the name of the log and of the unit planar-realms-update-<stamp>
#   component  core | web. Absent: the older whole-release update (deploy.sh <ref>, then a health check of everything).
#   countdown  seconds of the restart countdown for core (digits, 1..300; core clamps its configuration to 10..300)
#
# Component flow (card B of the deploy series), every phase recorded in <deploy root>/update-status.json and operations.json:
#   check      fetch the branch head (git ls-remote); head == deployed AND running commit of the component -> state up_to_date, nothing built or
#              restarted; head == deployed but not running -> no build, go straight to the restart ("built earlier, never restarted").
#   build      scripts/deploy.sh <ref> --component <c> --build-only (the game keeps running); a failed build changes nothing: state failed.
#   countdown  core only: status says phase countdown + the end time; CORE announces it to the players from that. The unit watches
#              <deploy root>/update-abort (written by core for an admin's abort, naming this unit): found -> state cancelled, release stays built.
#   cutover    scripts/deploy.sh --cutover <release> (switch current, restart planar-realms + planar-realms-telnet; web: planar-realms-web only).
#              The graceful stop of the game is the unit's SIGTERM handler (ShutdownCoordinator: notify, save, drain).
#   health     units active, telnet banner (core) or /login 200 (web), running/<c>.json holds the new commit, core's socket accepts a connection.
#              A problem -> state failed with the problems and the rollback command. Never rolls back by itself.
# It takes <deploy root>/update.lock (flock, non-blocking, exit 75). It never reads mongo.env and passes no credentials. Keeps the last 10 logs.
# Files are mode 600.
#
# Environment (all optional; the tests set them): MUD_DEPLOY_ROOT, MUD_SERVICE, MUD_WEB_SERVICE, MUD_TELNET_SERVICE,
#   MUD_UPDATE_WAIT (seconds to wait before the health check, default 15), MUD_HEALTH_URL (default http://127.0.0.1:5080/login),
#   MUD_HEALTH_TELNET_HOST (127.0.0.1), MUD_HEALTH_TELNET_PORT (7680), MUD_DEPLOY_SCRIPT (default: deploy.sh next to this script),
#   MUD_UPDATE_HEALTH_TIMEOUT (seconds the health check keeps trying, default 90), MUD_UPDATE_POLL (seconds between tries and countdown looks, default 1),
#   MUD_REPO_URL (where the head is read from; default: origin of the repository holding this script), MUD_RUN_DIRECTORY (core's run directory).
set -uo pipefail
umask 077

REF="${1:-}"
STAMP="${2:-}"
COMPONENT="${3:-}"
COUNTDOWN="${4-30}"      # absent: 30; present but empty: refused below
if ! [[ "$REF" =~ ^[A-Za-z0-9._/-]+$ ]] || [[ "$REF" == -* ]] || [[ "$REF" == *..* ]]; then
    echo "update-run: bad ref" >&2; exit 64
fi
if ! [[ "$STAMP" =~ ^[0-9]{8}-[0-9]{6}$ ]]; then
    echo "update-run: bad stamp" >&2; exit 64
fi
HANDOVER_ONLY="${5:--}"   # module updates: names whose deployed build is already the head's (only the hand-over is missing), or -
MODULE_NAMES=()
case "$COMPONENT" in
    ""|core|web) ;;
    module:*|modules:*)
        # module:<name> or modules:<a>,<b> (sorted; core built the text from names it checked itself). Checked again here.
        if [[ "$COMPONENT" == module:* ]]; then
            [[ "${COMPONENT#module:}" =~ ^[a-z0-9_]{1,60}$ ]] || { echo "update-run: bad component" >&2; exit 64; }
            MODULE_NAMES=("${COMPONENT#module:}")
        else
            [[ "${COMPONENT#modules:}" =~ ^[a-z0-9_]{1,60}(,[a-z0-9_]{1,60}){1,19}$ ]] || { echo "update-run: bad component" >&2; exit 64; }
            IFS=',' read -r -a MODULE_NAMES <<< "${COMPONENT#modules:}"
        fi
        if [ "$HANDOVER_ONLY" != "-" ]; then
            [[ "$HANDOVER_ONLY" =~ ^[a-z0-9_]{1,60}(,[a-z0-9_]{1,60}){0,19}$ ]] || { echo "update-run: bad hand-over list" >&2; exit 64; }
        fi ;;
    *) echo "update-run: bad component" >&2; exit 64 ;;
esac
if ! [[ "$COUNTDOWN" =~ ^[0-9]{1,3}$ ]] || [ "$((10#$COUNTDOWN))" -lt 1 ] || [ "$((10#$COUNTDOWN))" -gt 300 ]; then
    echo "update-run: bad countdown" >&2; exit 64
fi
COUNTDOWN=$((10#$COUNTDOWN))

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_SCRIPT="${MUD_DEPLOY_SCRIPT:-$SCRIPT_DIR/deploy.sh}"
DEPLOY_ROOT="${MUD_DEPLOY_ROOT:-$HOME/.local/share/mud}"
SERVICE="${MUD_SERVICE:-planar-realms}"
WEB_SERVICE="${MUD_WEB_SERVICE:-planar-realms-web}"
TELNET_SERVICE="${MUD_TELNET_SERVICE:-planar-realms-telnet}"
WAIT="${MUD_UPDATE_WAIT:-15}"
HEALTH_TIMEOUT="${MUD_UPDATE_HEALTH_TIMEOUT:-90}"
POLL="${MUD_UPDATE_POLL:-1}"
HEALTH_URL="${MUD_HEALTH_URL:-http://127.0.0.1:5080/login}"
TELNET_HOST="${MUD_HEALTH_TELNET_HOST:-127.0.0.1}"
TELNET_PORT="${MUD_HEALTH_TELNET_PORT:-7680}"
UNIT="planar-realms-update-$STAMP"
STATUS="$DEPLOY_ROOT/update-status.json"
LOG_DIR="$DEPLOY_ROOT/update-logs"
LOG="$LOG_DIR/$STAMP.log"
CURRENT="$DEPLOY_ROOT/current"
RELEASES="$DEPLOY_ROOT/releases"
ABORT_MARKER="$DEPLOY_ROOT/update-abort"

# shellcheck source=lib/ops.sh
. "$SCRIPT_DIR/lib/ops.sh"

mkdir -p "$DEPLOY_ROOT" "$LOG_DIR"

# Only one update at a time. Held by this process; the lock file is never read for content.
exec 8>"$DEPLOY_ROOT/update.lock"
if ! flock -n 8; then
    echo "update-run: another update is running" >&2
    exit 75
fi

# systemd user units do not inherit the shell's environment: find the SDK the way the auto-deploy job does.
if [ -z "${DOTNET_ROOT:-}" ]; then
    DOTNET_ROOT="/usr/share/dotnet"
    if [ -e /usr/local/bin/dotnet ]; then
        resolved="$(readlink -f /usr/local/bin/dotnet 2>/dev/null || true)"
        [ -n "$resolved" ] && [ -f "$resolved" ] && DOTNET_ROOT="$(dirname "$resolved")"
    fi
fi
export DOTNET_ROOT
export PATH="/usr/local/bin:$DOTNET_ROOT:${PATH:-/usr/bin:/bin}"
export XDG_RUNTIME_DIR="${XDG_RUNTIME_DIR:-/run/user/$(id -u)}"
export DBUS_SESSION_BUS_ADDRESS="${DBUS_SESSION_BUS_ADDRESS:-unix:path=$XDG_RUNTIME_DIR/bus}"

now() { date -u +%Y-%m-%dT%H:%M:%SZ; }

# JSON string escape: backslash, quote and control characters (tabs and newlines become spaces).
jstr() {
    local s
    s="$(printf '%s' "$1" | tr '\n\r\t' '   ' | tr -d '\000-\010\013\014\016-\037' | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')"
    printf '"%s"' "${s:0:200}"
}

STARTED="$(now)"
FROM_RELEASE=""
TO_RELEASE=""
FINAL_WRITTEN=0
PROBLEMS=()
PHASE=""
PHASE_MSG=""
TARGET_COMMIT=""
COUNTDOWN_ENDS=""
COUNTDOWN_LEN=0
RESULT_MSG=""

release_name() { [ -L "$CURRENT" ] && basename "$(readlink -f "$CURRENT")" || true; }

# write_status <state> <finishedAt> <exitCode or empty>
write_status() {
    local state="$1" finished="$2" code="$3" probs="" p
    for p in "${PROBLEMS[@]+"${PROBLEMS[@]}"}"; do
        [ -n "$probs" ] && probs="$probs,"
        probs="$probs$(jstr "$p")"
    done
    {
        printf '{"state":%s,"ref":%s,"startedAt":%s,"finishedAt":%s,"fromRelease":%s,"toRelease":%s,"exitCode":%s,"logPath":%s,"unit":%s,"problems":[%s],"component":%s,"phase":%s,"phaseMessage":%s,"targetCommit":%s,"countdownEndsAt":%s,"countdownSeconds":%s,"resultMessage":%s}\n' \
            "$(jstr "$state")" "$(jstr "$REF")" "$(jstr "$STARTED")" "$(jstr "$finished")" "$(jstr "$FROM_RELEASE")" "$(jstr "$TO_RELEASE")" \
            "${code:-null}" "$(jstr "$LOG")" "$(jstr "$UNIT")" "$probs" \
            "$(jstr "$COMPONENT")" "$(jstr "$PHASE")" "$(jstr "$PHASE_MSG")" "$(jstr "$TARGET_COMMIT")" "$(jstr "$COUNTDOWN_ENDS")" "$COUNTDOWN_LEN" "$(jstr "$RESULT_MSG")"
    } > "$STATUS.tmp" && chmod 600 "$STATUS.tmp" && mv -f "$STATUS.tmp" "$STATUS"
}

OP_ID=""
# set_phase <phase> <message>: the status file (state running) says where the operation is; the operations record gets one entry per phase.
set_phase() {
    PHASE="$1"; PHASE_MSG="$2"
    write_status running "" "" || true
    echo "update: $1: $2" >> "$LOG"
}
op_begin() { ops_begin "${COMPONENT:-all}" "$1" "$1" "${2:-}" "${3:-}" "$LOG"; OP_ID="$OPS_ID"; }
op_end() { ops_update "$OP_ID" "$1" "${2:-}" "${3:-}"; OP_ID=""; }

# If this script is killed (the unit's runtime limit, a stop) the state must not stay "running".
on_exit() {
    local rc=$?
    if [ "$FINAL_WRITTEN" -eq 0 ]; then
        PROBLEMS+=("The update was interrupted.")
        [ -n "$OP_ID" ] && op_end failed "The update was interrupted."
        write_status failed "$(now)" "$rc" || true
    fi
}
trap on_exit EXIT
trap 'exit 143' TERM INT HUP

ops_init "$DEPLOY_ROOT"
FROM_RELEASE="$(release_name)"
: > "$LOG"; chmod 600 "$LOG"
[ -n "$COMPONENT" ] && PHASE="check" && PHASE_MSG="checking the branch..."
write_status running "" "" || { echo "update-run: cannot write $STATUS" >&2; FINAL_WRITTEN=1; exit 70; }
{ echo "update: started $STARTED, ref $REF, unit $UNIT${COMPONENT:+, component $COMPONENT}"; echo "update: running from release ${FROM_RELEASE:-none}"; } >> "$LOG"

# finish <state> <exit code> <result message>: the one place the final state is written.
finish() {
    local state="$1" code="$2"
    RESULT_MSG="$3"
    PHASE_MSG="${4:-$PHASE_MSG}"
    # Keep the last 10 logs.
    ls -1t "$LOG_DIR"/*.log 2>/dev/null | tail -n +11 | while IFS= read -r old; do rm -f -- "$old"; done
    FINAL_WRITTEN=1
    write_status "$state" "$(now)" "$code"
    echo "update: $state${RESULT_MSG:+ - $RESULT_MSG}" >> "$LOG"
}

# ---------------------------------------------------------------------------------------------------------------------------------------------
# The older whole-release call (no component): deploy.sh <ref>, a fixed wait, a health check of the three units. Unchanged behaviour.
# ---------------------------------------------------------------------------------------------------------------------------------------------
if [ -z "$COMPONENT" ]; then
    # deploy.sh takes deploy.lock itself (exit 75 when another deploy, e.g. the auto-deploy job, is running). Close our lock fd for it so a child that
    # outlives it cannot keep update.lock held.
    "$DEPLOY_SCRIPT" "$REF" >> "$LOG" 2>&1 8>&-
    DEPLOY_RC=$?
    echo "update: deploy.sh exited $DEPLOY_RC" >> "$LOG"
    TO_RELEASE="$(release_name)"

    if [ "$DEPLOY_RC" -eq 75 ]; then
        PROBLEMS+=("Another deploy is running. Nothing was changed.")
    elif [ "$DEPLOY_RC" -ne 0 ]; then
        PROBLEMS+=("The deploy failed (exit $DEPLOY_RC). The previous release was restored if a restart failed; see the log.")
    else
        echo "update: waiting ${WAIT}s for the restarts, then checking health" >> "$LOG"
        sleep "$WAIT"
        for u in "$SERVICE" "$WEB_SERVICE" "$TELNET_SERVICE"; do
            state="$(systemctl --user is-active "$u" 2>/dev/null || true)"
            [ "$state" = "active" ] || PROBLEMS+=("$u is ${state:-unknown}")
        done
        code="$(curl -s -o /dev/null -m 10 -w '%{http_code}' "$HEALTH_URL" 2>/dev/null || true)"
        [ "$code" = "200" ] || PROBLEMS+=("/login did not answer 200 (got ${code:-nothing})")
        banner=""
        if exec 7<>"/dev/tcp/$TELNET_HOST/$TELNET_PORT" 2>/dev/null; then
            IFS= read -r -t 5 -n 4096 banner <&7 || true
            exec 7>&- 7<&-
        fi
        case "$banner" in
            *"Planar Realms"*) ;;
            *) PROBLEMS+=("telnet banner missing") ;;
        esac
        printf 'update: health problems: %s\n' "${#PROBLEMS[@]}" >> "$LOG"
    fi

    # Keep the last 10 logs.
    ls -1t "$LOG_DIR"/*.log 2>/dev/null | tail -n +11 | while IFS= read -r old; do rm -f -- "$old"; done

    FINISHED="$(now)"
    if [ "${#PROBLEMS[@]}" -eq 0 ]; then
        FINAL_WRITTEN=1
        write_status ok "$FINISHED" "$DEPLOY_RC"
        echo "update: ok ($TO_RELEASE)" >> "$LOG"
        exit 0
    fi
    FINAL_WRITTEN=1
    write_status failed "$FINISHED" "$DEPLOY_RC"
    echo "update: failed" >> "$LOG"
    exit 1
fi

# ---------------------------------------------------------------------------------------------------------------------------------------------
# The component flow.
# ---------------------------------------------------------------------------------------------------------------------------------------------
rm -f "$ABORT_MARKER"     # a marker is only ever meaningful for the unit it names; one left over from before is not ours
if [ "$COMPONENT" = "core" ]; then COUNTDOWN_LEN="$COUNTDOWN"; fi

# <manifest.json dir> <component> -> the commit it records, else the short sha in RELEASE (a release the old script made), else nothing.
deployed_commit() {
    python3 -I -c '
import json, os, sys
d, c = sys.argv[1], sys.argv[2]
try:
    with open(os.path.join(d, "manifest.json")) as f:
        print(json.load(f).get("components", {}).get(c, {}).get("commit", ""))
        sys.exit(0)
except Exception:
    pass
try:
    with open(os.path.join(d, "RELEASE")) as f:
        parts = f.read().split()
        print(parts[1] if len(parts) > 1 else "")
except Exception:
    pass
' "$1" "$2" 2>/dev/null || true
}

# The commit the running process of <component> records (running/<c>.json), empty when there is no record or its process is gone.
running_commit() {
    python3 -I -c '
import json, os, sys
root, c = sys.argv[1], sys.argv[2]
try:
    with open(os.path.join(root, "running", c + ".json")) as f:
        r = json.load(f)
    pid = int(r.get("pid", 0))
    if pid > 0:
        try:
            os.kill(pid, 0)
        except ProcessLookupError:
            sys.exit(0)
        except PermissionError:
            pass
    print(r.get("commit", ""))
except Exception:
    pass
' "$DEPLOY_ROOT" "$1" 2>/dev/null || true
}

# same_commit <a> <b>: equal, or one is an abbreviation (at least 7 hex) of the other.
same_commit() {
    python3 -I -c '
import sys
a, b = sys.argv[1], sys.argv[2]
if not a or not b:
    sys.exit(1)
s, l = (a, b) if len(a) <= len(b) else (b, a)
sys.exit(0 if len(s) >= 7 and l.startswith(s) else 1)
' "$1" "$2" 2>/dev/null
}

SRC_REPO="$(git -C "$SCRIPT_DIR" rev-parse --show-toplevel 2>/dev/null || echo "$SCRIPT_DIR/..")"
REPO_URL="${MUD_REPO_URL:-$(git -C "$SRC_REPO" remote get-url origin 2>/dev/null || true)}"

fail_now() { # <problem> <exit code>
    PROBLEMS+=("$1")
    finish failed "${2:-1}" "$1"
    exit 1
}

# ---------------------------------------------------------------------------------------------------------------------------------------------
# The module flow (card D): module:<name> or modules:<a>,<b>. ONE fetch, ONE build pass, ONE release folder, ONE switch of `current` (no unit is
# restarted), then CORE hands each running enabled module over, one at a time, alphabetical (core's ModuleUpdateDriver sees phase "handover" in the
# status file, writes module-handover.json, and sets done). Failure rule: a failed build/verify/place changes nothing; a failed hand-over leaves that
# module on its old build and the others go on; the end state is then "partial" (some failed) or "failed" (all failed).
# Phases in the status file: check, build, verify, place, handover, health. Per-module results: <deploy root>/module-update.json (this script) and
# module-handover.json (core), both naming this unit.
# ---------------------------------------------------------------------------------------------------------------------------------------------
if [ "${#MODULE_NAMES[@]}" -gt 0 ]; then
    MOD_FILE="$DEPLOY_ROOT/module-update.json"
    HAND_FILE="$DEPLOY_ROOT/module-handover.json"
    HANDOVER_TIMEOUT="${MUD_UPDATE_HANDOVER_TIMEOUT:-$(( 200 * ${#MODULE_NAMES[@]} + 60 ))}"
    declare -A M_STATE M_STEP M_MSG M_HEALTH_MSG
    for n in "${MODULE_NAMES[@]}"; do M_STATE[$n]=pending; M_STEP[$n]=""; M_MSG[$n]=""; done
    rm -f "$HAND_FILE" "$MOD_FILE"

    write_modules() { # the per-module list for the page; only this unit's operation
        local args=() n
        for n in "${MODULE_NAMES[@]}"; do args+=("$n|${M_STATE[$n]}|${M_STEP[$n]}|${M_MSG[$n]}"); done
        python3 -I - "$MOD_FILE" "$UNIT" "${args[@]}" <<'PY' 2>/dev/null || true
import json, os, sys
path, unit, rows = sys.argv[1], sys.argv[2], sys.argv[3:]
mods = []
for r in rows:
    name, state, step, msg = (r.split('|', 3) + ['', '', '', ''])[:4]
    mods.append({'name': name, 'state': state, 'step': step, 'message': msg[:200]})
tmp = path + '.tmp'
fd = os.open(tmp, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
with os.fdopen(fd, 'w') as f:
    json.dump({'unit': unit, 'modules': mods}, f)
os.replace(tmp, path)
PY
    }
    mod_all() { local n; for n in "${MODULE_NAMES[@]}"; do M_STATE[$n]="$1"; M_STEP[$n]="$2"; M_MSG[$n]="$3"; done; write_modules; }

    # <manifest dir> <module> -> the commit the manifest records for it (else empty)
    module_commit() {
        python3 -I -c '
import json, os, sys
try:
    with open(os.path.join(sys.argv[1], "manifest.json")) as f:
        print(json.load(f).get("modules", {}).get(sys.argv[2], {}).get("commit", ""))
except Exception:
    pass' "$1" "$2" 2>/dev/null || true
    }

    # the last interesting line of the log, shortened (the page filters it again)
    log_hint() { grep -v '^update:' "$LOG" 2>/dev/null | grep -Ei 'error|fail|did not|does not|no executable' | tail -n 1 | cut -c1-180; }

    module_fail() { # <step> <problem> : a failure that stops everything before anything changed
        local step="$1" problem="$2" n
        for n in "${MODULE_NAMES[@]}"; do
            if [ "${M_STATE[$n]}" != failed ]; then M_STATE[$n]=skipped; M_STEP[$n]="$step"; M_MSG[$n]="Not updated: nothing was changed."; fi
        done
        write_modules
        fail_now "$problem" 1
    }

    COMPONENT_WORD="$COMPONENT"
    BUILD_NAMES=()
    for n in "${MODULE_NAMES[@]}"; do
        case ",$HANDOVER_ONLY," in *",$n,"*) ;; *) BUILD_NAMES+=("$n") ;; esac
    done
    write_modules

    # ---- 1. check ----
    op_begin check
    HEAD_COMMIT=""
    if [ -n "$REPO_URL" ]; then
        HEAD_COMMIT="$(timeout 60 git ls-remote -- "$REPO_URL" "refs/heads/$REF" 2>>"$LOG" | awk 'NR==1{print $1}' || true)"
    fi
    if ! [[ "$HEAD_COMMIT" =~ ^[0-9a-f]{40}$ ]]; then
        op_end failed "the branch could not be read"
        mod_all failed check "The branch could not be read."
        fail_now "The branch $REF could not be read from the remote. Nothing was changed." 1
    fi
    TARGET_COMMIT="$HEAD_COMMIT"; SHORT="${HEAD_COMMIT:0:10}"
    op_end ok "head $SHORT" "$HEAD_COMMIT"
    echo "update: modules ${MODULE_NAMES[*]}; build ${BUILD_NAMES[*]:-none}; hand-over only ${HANDOVER_ONLY}" >> "$LOG"

    RELEASE_ID=""
    if [ "${#BUILD_NAMES[@]}" -gt 0 ]; then
        # ---- 2. build (one pass; the game keeps running) ----
        if [ "${#BUILD_NAMES[@]}" -eq 1 ]; then BUILD_COMPONENT="module:${BUILD_NAMES[0]}"; else BUILD_COMPONENT="modules:$(IFS=,; echo "${BUILD_NAMES[*]}")"; fi
        set_phase build "building ${BUILD_NAMES[*]} at $SHORT..."
        for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=running; M_STEP[$n]=build; done; write_modules
        "$DEPLOY_SCRIPT" "$REF" --component "$BUILD_COMPONENT" --build-only >> "$LOG" 2>&1 8>&-
        BUILD_RC=$?
        echo "update: deploy.sh --build-only exited $BUILD_RC" >> "$LOG"
        if [ "$BUILD_RC" -eq 75 ]; then
            module_fail build "Another deploy is running. Nothing was changed."
        elif [ "$BUILD_RC" -ne 0 ]; then
            # Name the module that broke the build when the log says so; all-or-nothing: nothing was switched.
            named=0
            for n in "${BUILD_NAMES[@]}"; do
                hint="$(grep -Ei "module '$n'|MUD\.Modules\.$n\b|modules/$n/" "$LOG" 2>/dev/null | grep -Ei 'error|fail|did not|does not|no executable' | tail -n 1 | cut -c1-180 || true)"
                if [ -n "$hint" ]; then M_STATE[$n]=failed; M_STEP[$n]=build; M_MSG[$n]="$hint"; named=$((named + 1)); fi
            done
            if [ "$named" -eq 0 ]; then
                for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=failed; M_STEP[$n]=build; M_MSG[$n]="$(log_hint)"; done
            fi
            module_fail build "The build failed (exit $BUILD_RC). Nothing was changed; the old modules keep serving. See the log."
        fi
        RELEASE_ID="$(grep '^BUILT_RELEASE ' "$LOG" | tail -n 1 | awk '{print $2}')"
        if ! [[ "$RELEASE_ID" =~ ^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}$ ]] || [ ! -d "$RELEASES/$RELEASE_ID" ]; then
            module_fail build "The build did not report a release. Nothing was changed."
        fi
        for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=built; M_STEP[$n]=build; M_MSG[$n]=""; done; write_modules

        # ---- 3. verify: each built module must run and describe itself (deploy.sh checked once; this is the page's own phase) ----
        set_phase verify "checking that ${BUILD_NAMES[*]} describe themselves..."
        VERIFY_ROOT="${DOTNET_ROOT:-/usr/share/dotnet}"
        for n in "${BUILD_NAMES[@]}"; do
            exe="$RELEASES/$RELEASE_ID/modules/$n/$n"
            if [ ! -f "$exe" ] || [ ! -x "$exe" ]; then
                M_STATE[$n]=failed; M_STEP[$n]=verify; M_MSG[$n]="The build has no executable modules/$n/$n."
                module_fail verify "Module $n has no executable in the new release. Nothing was changed."
            fi
            desc="$(DOTNET_ROOT="$VERIFY_ROOT" timeout 30 "$exe" --describe 2>&1)" || desc=""
            if ! printf '%s' "$desc" | python3 -I -c 'import json,sys; d=json.load(sys.stdin); assert isinstance(d,dict) and d.get("name")==sys.argv[1]' "$n" 2>/dev/null; then
                M_STATE[$n]=failed; M_STEP[$n]=verify; M_MSG[$n]="--describe did not print valid JSON naming the module."
                module_fail verify "Module $n did not describe itself. Nothing was changed."
            fi
        done
        TO_RELEASE="$RELEASE_ID"

        # ---- 4. place: switch `current` to the new release. No unit is restarted (built = module:... restarts nothing). ----
        set_phase place "putting the new release in place..."
        "$DEPLOY_SCRIPT" --cutover "$RELEASE_ID" >> "$LOG" 2>&1 8>&-
        CUT_RC=$?
        echo "update: deploy.sh --cutover exited $CUT_RC" >> "$LOG"
        TO_RELEASE="$(release_name)"
        if [ "$CUT_RC" -eq 75 ]; then
            for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=failed; M_STEP[$n]=verify; M_MSG[$n]="Another deploy is running."; done
            module_fail place "Another deploy is running. The new release is built but was not switched."
        elif [ "$CUT_RC" -ne 0 ]; then
            for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=failed; M_STEP[$n]=verify; M_MSG[$n]="$(log_hint)"; done
            module_fail place "The release could not be put in place (exit $CUT_RC). The old modules keep serving; see the log."
        fi
        for n in "${BUILD_NAMES[@]}"; do M_STATE[$n]=pending; M_STEP[$n]=""; M_MSG[$n]=""; done
        write_modules
    fi

    # ---- 5. hand-over: core's driver does it, one module at a time. We wait for module-handover.json (this unit, done:true). ----
    set_phase handover "handing the running modules over..."
    HAND_END=$(( $(date +%s) + HANDOVER_TIMEOUT ))
    HAND_DONE=0
    while :; do
        got="$(python3 -I - "$HAND_FILE" "$UNIT" <<'PY' 2>/dev/null || true
import json, sys
try:
    with open(sys.argv[1]) as f:
        d = json.load(f)
    if d.get('unit') == sys.argv[2] and d.get('done') is True:
        for r in d.get('results', []):
            n, s, st, m = (str(r.get(k, '')).replace('|', '/').replace('\n', ' ') for k in ('name', 'state', 'step', 'message'))
            print('%s|%s|%s|%s' % (n, s, st, m))
        print('DONE')
except Exception:
    pass
PY
)"
        case "$got" in *DONE*) HAND_DONE=1; break ;; esac
        [ "$(date +%s)" -ge "$HAND_END" ] && break
        sleep "$POLL"
    done
    if [ "$HAND_DONE" -eq 0 ]; then
        for n in "${MODULE_NAMES[@]}"; do
            if [ "${M_STATE[$n]}" = pending ] || [ "${M_STATE[$n]}" = running ]; then M_STATE[$n]=failed; M_STEP[$n]=start-new; M_MSG[$n]="Core did not hand the module over in time. The new release is in place."; fi
        done
        write_modules
    else
        while IFS='|' read -r n s st m; do
            [ "$n" = DONE ] && continue
            [[ "$n" =~ ^[a-z0-9_]{1,60}$ ]] || continue
            [ -n "${M_STATE[$n]+x}" ] || continue
            case "$s" in ok|placed|failed|skipped|pending|running) ;; *) continue ;; esac
            M_STATE[$n]="$s"; M_STEP[$n]="$st"; M_MSG[$n]="$m"
        done <<< "$got"
        write_modules
    fi

    # ---- 6. health: every module handed over (ok) is Ready on the new build: running/modules/<name>.json holds the commit `current` has for it ----
    set_phase health "checking the modules..."
    op_begin health "" "$TARGET_COMMIT"
    HEALTH_END=$(( $(date +%s) + HEALTH_TIMEOUT ))
    while :; do
        pending_health=0
        for n in "${MODULE_NAMES[@]}"; do
            [ "${M_STATE[$n]}" = ok ] || continue
            want="$(module_commit "$CURRENT" "$n")"
            have="$(running_commit "modules/$n")"
            if [ -n "$want" ] && same_commit "$want" "$have"; then continue; fi
            pending_health=$((pending_health + 1))
            M_HEALTH_MSG[$n]="running/modules/$n.json does not hold ${want:0:10} (it says ${have:0:10})"
        done 2>/dev/null
        [ "$pending_health" -eq 0 ] && break
        [ "$(date +%s)" -ge "$HEALTH_END" ] && break
        sleep "$POLL"
    done
    for n in "${MODULE_NAMES[@]}"; do
        if [ "${M_STATE[$n]}" = ok ]; then
            want="$(module_commit "$CURRENT" "$n")"; have="$(running_commit "modules/$n")"
            if ! { [ -n "$want" ] && same_commit "$want" "$have"; }; then
                M_STATE[$n]=failed; M_STEP[$n]=health; M_MSG[$n]="Handed over, but running/modules/$n.json does not hold the new commit (${want:0:10})."
            fi
        fi
    done
    write_modules

    # ---- the end state ----
    FAILED=0; OKN=0; failed_names=""
    for n in "${MODULE_NAMES[@]}"; do
        case "${M_STATE[$n]}" in
            failed) FAILED=$((FAILED + 1)); failed_names="${failed_names:+$failed_names, }$n"; PROBLEMS+=("$n: ${M_STEP[$n]:-?}: ${M_MSG[$n]}") ;;
            ok|placed) OKN=$((OKN + 1)) ;;
        esac
    done
    echo "update: modules ok/placed $OKN, failed $FAILED" >> "$LOG"
    if [ "$FAILED" -eq 0 ]; then
        op_end ok "modules updated to $SHORT"
        finish ok 0 "${#MODULE_NAMES[@]} module(s) updated to $SHORT" "done"
        exit 0
    fi
    PROBLEMS+=("Roll back with: $SCRIPT_DIR/deploy.sh --rollback")
    if [ "$OKN" -eq 0 ]; then
        op_end failed "all module hand-overs failed: $failed_names"
        finish failed 1 "No module could be updated: $failed_names. The old builds keep serving where the hand-over did not happen." "done"
        exit 1
    fi
    op_end failed "partial: failed for $failed_names"
    finish partial 1 "$OKN of ${#MODULE_NAMES[@]} module(s) updated; failed: $failed_names. Those modules keep their old build." "done"
    exit 1
fi

# ---- 1. check ----
op_begin check
HEAD_COMMIT=""
if [ -n "$REPO_URL" ]; then
    HEAD_COMMIT="$(timeout 60 git ls-remote -- "$REPO_URL" "refs/heads/$REF" 2>>"$LOG" | awk 'NR==1{print $1}' || true)"
fi
if ! [[ "$HEAD_COMMIT" =~ ^[0-9a-f]{40}$ ]]; then
    op_end failed "the branch could not be read"
    fail_now "The branch $REF could not be read from the remote. Nothing was changed." 1
fi
TARGET_COMMIT="$HEAD_COMMIT"
DEPLOYED="$(deployed_commit "$CURRENT" "$COMPONENT")"
RUNNING="$(running_commit "$COMPONENT")"
echo "update: head ${HEAD_COMMIT:0:10}, deployed ${DEPLOYED:0:10}, running ${RUNNING:0:10}" >> "$LOG"
SHORT="${HEAD_COMMIT:0:10}"

if same_commit "$HEAD_COMMIT" "$DEPLOYED" && same_commit "$HEAD_COMMIT" "$RUNNING"; then
    op_end up_to_date "Already up to date at $SHORT" "$HEAD_COMMIT"
    PHASE="check"
    finish up_to_date 0 "Already up to date at $SHORT" "up to date"
    exit 0
fi

RELEASE_ID=""
SKIP_BUILD=0
if same_commit "$HEAD_COMMIT" "$DEPLOYED"; then
    # Built and switched earlier, never restarted into: nothing to build.
    SKIP_BUILD=1
    op_end ok "$SHORT is deployed but not running; restarting only" "$HEAD_COMMIT"
    echo "update: $SHORT is already deployed but the $COMPONENT process runs ${RUNNING:-an unknown commit}; skipping the build, going to the restart" >> "$LOG"
else
    op_end ok "head $SHORT, deployed ${DEPLOYED:0:10}" "$HEAD_COMMIT"
fi

# ---- 2. build (the game keeps running) ----
if [ "$SKIP_BUILD" -eq 0 ]; then
    set_phase build "building $COMPONENT at $SHORT..."
    "$DEPLOY_SCRIPT" "$REF" --component "$COMPONENT" --build-only >> "$LOG" 2>&1 8>&-
    BUILD_RC=$?
    echo "update: deploy.sh --build-only exited $BUILD_RC" >> "$LOG"
    if [ "$BUILD_RC" -eq 75 ]; then
        fail_now "Another deploy is running. Nothing was changed." 75
    elif [ "$BUILD_RC" -ne 0 ]; then
        fail_now "The build failed (exit $BUILD_RC). Nothing was changed; the game keeps running. See the log." "$BUILD_RC"
    fi
    RELEASE_ID="$(grep '^BUILT_RELEASE ' "$LOG" | tail -n 1 | awk '{print $2}')"
    if ! [[ "$RELEASE_ID" =~ ^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}$ ]] || [ ! -d "$RELEASES/$RELEASE_ID" ]; then
        fail_now "The build did not report a release. Nothing was changed." 1
    fi
    BUILT_COMMIT="$(deployed_commit "$RELEASES/$RELEASE_ID" "$COMPONENT")"
    if [[ "$BUILT_COMMIT" =~ ^[0-9a-f]{40}$ ]]; then TARGET_COMMIT="$BUILT_COMMIT"; SHORT="${TARGET_COMMIT:0:10}"; fi
    TO_RELEASE="$RELEASE_ID"
fi

# ---- 3. countdown (core only) ----
if [ "$COMPONENT" = "core" ]; then
    op_begin countdown "$RUNNING" "$TARGET_COMMIT"
    END_EPOCH=$(( $(date +%s) + COUNTDOWN ))
    COUNTDOWN_ENDS="$(date -u -d "@$END_EPOCH" +%Y-%m-%dT%H:%M:%SZ)"
    set_phase countdown "restart in $COUNTDOWN s"
    echo "update: countdown of $COUNTDOWN s started; core announces it; an admin can abort until $COUNTDOWN_ENDS" >> "$LOG"
    ABORTED=0
    while [ "$(date +%s)" -lt "$END_EPOCH" ]; do
        if [ -f "$ABORT_MARKER" ] && [ "$(head -c 100 "$ABORT_MARKER" 2>/dev/null | tr -d '\n')" = "$UNIT" ]; then ABORTED=1; break; fi
        sleep "$POLL"
    done
    # One last look: an abort that arrived in the final instant still wins over the cutover.
    if [ "$ABORTED" -eq 0 ] && [ -f "$ABORT_MARKER" ] && [ "$(head -c 100 "$ABORT_MARKER" 2>/dev/null | tr -d '\n')" = "$UNIT" ]; then ABORTED=1; fi
    if [ "$ABORTED" -eq 1 ]; then
        rm -f "$ABORT_MARKER"
        COUNTDOWN_ENDS=""
        op_end cancelled "restart cancelled by an admin"
        if [ -n "$RELEASE_ID" ]; then
            MSG="Restart cancelled. Release $RELEASE_ID is built but not switched; the game keeps running."
        else
            MSG="Restart cancelled. The game keeps running."
        fi
        TO_RELEASE=""
        finish cancelled 0 "$MSG" "cancelled"
        exit 0
    fi
    op_end ok "countdown finished"
fi

# ---- 4. cutover ----
set_phase cutover "switching and restarting..."
COUNTDOWN_ENDS=""
if [ -n "$RELEASE_ID" ]; then
    "$DEPLOY_SCRIPT" --cutover "$RELEASE_ID" >> "$LOG" 2>&1 8>&-
    CUT_RC=$?
    echo "update: deploy.sh --cutover exited $CUT_RC" >> "$LOG"
    TO_RELEASE="$(release_name)"
    if [ "$CUT_RC" -eq 75 ]; then
        fail_now "Another deploy is running. The new release is built but was not switched." 75
    elif [ "$CUT_RC" -ne 0 ]; then
        PROBLEMS+=("The switch failed (exit $CUT_RC). The previous release was restored if a restart failed; see the log.")
        finish failed "$CUT_RC" "The switch failed." 
        exit 1
    fi
else
    # Restart only: current already holds the commit; the process just has to be started again.
    if [ "$COMPONENT" = "core" ]; then UNITS=("$SERVICE" "$TELNET_SERVICE"); else UNITS=("$WEB_SERVICE"); fi
    for u in "${UNITS[@]}"; do
        if ! systemctl --user restart "$u" >> "$LOG" 2>&1; then
            fail_now "Restarting $u failed. See the log." 1
        fi
    done
    TO_RELEASE="$(release_name)"
fi

# ---- 5. health ----
set_phase health "waiting for the restart and checking health..."
op_begin health "" "$TARGET_COMMIT"
sleep "$WAIT"

health_problems() { # fills HP with what is wrong now
    HP=()
    local u state code banner
    if [ "$COMPONENT" = "core" ]; then
        for u in "$SERVICE" "$TELNET_SERVICE"; do
            state="$(systemctl --user is-active "$u" 2>/dev/null || true)"
            [ "$state" = "active" ] || HP+=("$u is ${state:-unknown}")
        done
        banner=""
        if exec 7<>"/dev/tcp/$TELNET_HOST/$TELNET_PORT" 2>/dev/null; then
            IFS= read -r -t 5 -n 4096 banner <&7 || true
            exec 7>&- 7<&-
        fi
        case "$banner" in
            *"Planar Realms"*) ;;
            *) HP+=("telnet banner missing") ;;
        esac
        local run_dir="${MUD_RUN_DIRECTORY:-${XDG_RUNTIME_DIR:-/run/user/$(id -u)}/mud}"
        python3 -I -c '
import socket, sys
s = socket.socket(socket.AF_UNIX)
s.settimeout(5)
try:
    s.connect(sys.argv[1] + "/frontends.sock")
except Exception:
    sys.exit(1)
' "$run_dir" 2>/dev/null || HP+=("core does not accept connections on its admin socket")
    else
        state="$(systemctl --user is-active "$WEB_SERVICE" 2>/dev/null || true)"
        [ "$state" = "active" ] || HP+=("$WEB_SERVICE is ${state:-unknown}")
        code="$(curl -s -o /dev/null -m 10 -w '%{http_code}' "$HEALTH_URL" 2>/dev/null || true)"
        [ "$code" = "200" ] || HP+=("/login did not answer 200 (got ${code:-nothing})")
    fi
    local now_running
    now_running="$(running_commit "$COMPONENT")"
    same_commit "$TARGET_COMMIT" "$now_running" || HP+=("running/$COMPONENT.json does not hold ${TARGET_COMMIT:0:10} (it says ${now_running:0:10})")
}

HEALTH_END=$(( $(date +%s) + HEALTH_TIMEOUT ))
while :; do
    health_problems
    [ "${#HP[@]}" -eq 0 ] && break
    [ "$(date +%s)" -ge "$HEALTH_END" ] && break
    sleep "$POLL"
done
printf 'update: health problems: %s\n' "${#HP[@]}" >> "$LOG"
if [ "${#HP[@]}" -gt 0 ]; then
    PROBLEMS+=("${HP[@]}")
    PROBLEMS+=("Roll back with: $SCRIPT_DIR/deploy.sh --rollback")
    op_end failed "health check failed: ${HP[0]}"
    finish failed 1 "The health check failed. Nothing was rolled back."
    exit 1
fi
op_end ok "healthy at $SHORT"
finish ok 0 "$COMPONENT updated to $SHORT" "done"
exit 0
