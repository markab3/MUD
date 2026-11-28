#!/usr/bin/env bash
# Runs ONE website-triggered update inside its own transient systemd user unit (started by core with systemd-run, see
# specs/DEPLOYMENT.md "Updating from the website"). Not meant to be run by hand, but it is safe to: it takes a lock.
#
# Usage: scripts/update-run.sh <ref> <stamp>
#   ref    a branch name (strict pattern; the same value core validated from its configuration)
#   stamp  UTC time stamp yyyymmdd-HHMMSS, also the name of the log and of the unit planar-realms-update-<stamp>
#
# What it does: takes <deploy root>/update.lock (flock, non-blocking), writes <deploy root>/update-status.json (state running), runs
# scripts/deploy.sh <ref> with all output to <deploy root>/update-logs/<stamp>.log, waits for the restarts, health-checks the three units,
# /login and the telnet banner, then writes the final state (ok or failed with the problems). It never rolls back by itself (deploy.sh restores
# the previous release when a restart fails). It never reads mongo.env and passes no credentials. Keeps the last 10 logs. Files are mode 600.
#
# Environment (all optional; the tests set them): MUD_DEPLOY_ROOT, MUD_SERVICE, MUD_WEB_SERVICE, MUD_TELNET_SERVICE,
#   MUD_UPDATE_WAIT (seconds to wait before the health check, default 15), MUD_HEALTH_URL (default http://127.0.0.1:5080/login),
#   MUD_HEALTH_TELNET_HOST (127.0.0.1), MUD_HEALTH_TELNET_PORT (7680), MUD_DEPLOY_SCRIPT (default: deploy.sh next to this script).
set -uo pipefail
umask 077

REF="${1:-}"
STAMP="${2:-}"
if ! [[ "$REF" =~ ^[A-Za-z0-9._/-]+$ ]] || [[ "$REF" == -* ]] || [[ "$REF" == *..* ]]; then
    echo "update-run: bad ref" >&2; exit 64
fi
if ! [[ "$STAMP" =~ ^[0-9]{8}-[0-9]{6}$ ]]; then
    echo "update-run: bad stamp" >&2; exit 64
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
DEPLOY_SCRIPT="${MUD_DEPLOY_SCRIPT:-$SCRIPT_DIR/deploy.sh}"
DEPLOY_ROOT="${MUD_DEPLOY_ROOT:-$HOME/.local/share/mud}"
SERVICE="${MUD_SERVICE:-planar-realms}"
WEB_SERVICE="${MUD_WEB_SERVICE:-planar-realms-web}"
TELNET_SERVICE="${MUD_TELNET_SERVICE:-planar-realms-telnet}"
WAIT="${MUD_UPDATE_WAIT:-15}"
HEALTH_URL="${MUD_HEALTH_URL:-http://127.0.0.1:5080/login}"
TELNET_HOST="${MUD_HEALTH_TELNET_HOST:-127.0.0.1}"
TELNET_PORT="${MUD_HEALTH_TELNET_PORT:-7680}"
UNIT="planar-realms-update-$STAMP"
STATUS="$DEPLOY_ROOT/update-status.json"
LOG_DIR="$DEPLOY_ROOT/update-logs"
LOG="$LOG_DIR/$STAMP.log"
CURRENT="$DEPLOY_ROOT/current"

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

release_name() { [ -L "$CURRENT" ] && basename "$(readlink -f "$CURRENT")" || true; }

# write_status <state> <finishedAt> <exitCode or empty>
write_status() {
    local state="$1" finished="$2" code="$3" probs="" p
    for p in "${PROBLEMS[@]+"${PROBLEMS[@]}"}"; do
        [ -n "$probs" ] && probs="$probs,"
        probs="$probs$(jstr "$p")"
    done
    {
        printf '{"state":%s,"ref":%s,"startedAt":%s,"finishedAt":%s,"fromRelease":%s,"toRelease":%s,"exitCode":%s,"logPath":%s,"unit":%s,"problems":[%s]}\n' \
            "$(jstr "$state")" "$(jstr "$REF")" "$(jstr "$STARTED")" "$(jstr "$finished")" "$(jstr "$FROM_RELEASE")" "$(jstr "$TO_RELEASE")" \
            "${code:-null}" "$(jstr "$LOG")" "$(jstr "$UNIT")" "$probs"
    } > "$STATUS.tmp" && chmod 600 "$STATUS.tmp" && mv -f "$STATUS.tmp" "$STATUS"
}

# If this script is killed (the unit's runtime limit, a stop) the state must not stay "running".
on_exit() {
    local rc=$?
    if [ "$FINAL_WRITTEN" -eq 0 ]; then
        PROBLEMS+=("The update was interrupted.")
        write_status failed "$(now)" "$rc" || true
    fi
}
trap on_exit EXIT
trap 'exit 143' TERM INT HUP

FROM_RELEASE="$(release_name)"
: > "$LOG"; chmod 600 "$LOG"
write_status running "" "" || { echo "update-run: cannot write $STATUS" >&2; FINAL_WRITTEN=1; exit 70; }
{ echo "update: started $STARTED, ref $REF, unit $UNIT"; echo "update: running from release ${FROM_RELEASE:-none}"; } >> "$LOG"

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
