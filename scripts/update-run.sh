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
case "$COMPONENT" in
    ""|core|web) ;;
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
