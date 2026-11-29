#!/usr/bin/env bash
# Deploy Planar Realms (MUD.Main), the telnet host (MUD.Telnet.Host) and the website (MUD.Web) as one versioned
# release and restart the user services (the web and telnet units only if they are enabled).
#
# Usage: scripts/deploy.sh [ref]          (default ref: hermes)
#        scripts/deploy.sh --rollback     (switch back to the previous release)
#
# Environment overrides:
#   MUD_DEPLOY_ROOT   install root            (default: $HOME/.local/share/mud)
#   MUD_SERVICE       systemd user unit name   (default: planar-realms)
#   MUD_WEB_SERVICE   web user unit name       (default: planar-realms-web)
#   MUD_TELNET_SERVICE telnet host unit name   (default: planar-realms-telnet)
#   MUD_KEEP_RELEASES releases to retain       (default: 5, minimum 2)
#   MUD_REPO_URL      remote to fetch from     (default: origin of the repo holding this script)
#
# Only one deploy runs at a time (flock on $MUD_DEPLOY_ROOT/deploy.lock); when another is running this exits 75.
set -euo pipefail

DEPLOY_ROOT="${MUD_DEPLOY_ROOT:-$HOME/.local/share/mud}"
SERVICE="${MUD_SERVICE:-planar-realms}"
WEB_SERVICE="${MUD_WEB_SERVICE:-planar-realms-web}"
TELNET_SERVICE="${MUD_TELNET_SERVICE:-planar-realms-telnet}"
KEEP="${MUD_KEEP_RELEASES:-5}"
RELEASES="$DEPLOY_ROOT/releases"
CURRENT="$DEPLOY_ROOT/current"

die() { echo "deploy: $*" >&2; exit 1; }

# Atomically point $CURRENT at the given release directory.
switch_to() {
    ln -sfn "$1" "$CURRENT.new"
    mv -T "$CURRENT.new" "$CURRENT"
}

restart_service() {
    systemctl --user restart "$SERVICE"
}

# Restart the web unit if (and only if) it is enabled. Returns non-zero on restart failure.
restart_web_service() {
    if systemctl --user is-enabled --quiet "$WEB_SERVICE" 2>/dev/null; then
        systemctl --user restart "$WEB_SERVICE"
    else
        echo "deploy: $WEB_SERVICE is not enabled; not restarting it"
    fi
}

# Restart the telnet host unit if (and only if) it is enabled. Returns non-zero on restart failure.
# Core no longer serves telnet (card P7-3); the telnet unit is the only way in, so it is restarted whenever it is enabled.
restart_telnet_service() {
    if systemctl --user is-enabled --quiet "$TELNET_SERVICE" 2>/dev/null; then
        systemctl --user restart "$TELNET_SERVICE"
    else
        echo "deploy: $TELNET_SERVICE is not enabled; not restarting it"
    fi
}

print_rollback() {
    echo "To roll back:  $0 --rollback"
    echo "  (or manually: ln -sfn <previous release dir> $CURRENT && systemctl --user restart $SERVICE $TELNET_SERVICE $WEB_SERVICE)"
}

rollback() {
    [ -L "$CURRENT" ] || die "no current release to roll back from"
    local cur prev
    cur="$(readlink -f "$CURRENT")"
    prev=""
    # Newest-first list of releases other than the current one.
    while IFS= read -r d; do
        if [ "$d" != "$cur" ]; then prev="$d"; break; fi
    done < <(find "$RELEASES" -mindepth 1 -maxdepth 1 -type d | sort -r)
    [ -n "$prev" ] || die "no previous release found in $RELEASES"
    echo "Rolling back: $cur -> $prev"
    switch_to "$prev"
    restart_service
    # Releases made before the telnet host existed have no telnet/ directory; do not fail the rollback.
    restart_telnet_service || echo "deploy: restart of $TELNET_SERVICE failed (does $prev contain telnet/?); check journalctl --user -u $TELNET_SERVICE" >&2
    # Releases made before the web site existed have no web/ directory; do not fail the rollback.
    restart_web_service || echo "deploy: restart of $WEB_SERVICE failed (does $prev contain web/?); check journalctl --user -u $WEB_SERVICE" >&2
    echo "Rolled back to $(basename "$prev"). Previous (bad) release kept at $cur."
}

# One deploy (or rollback) at a time, whoever starts it: the website's Update button, the auto-deploy job or a person. Non-blocking flock on
# <deploy root>/deploy.lock; when it is held this exits 75 (EX_TEMPFAIL) without touching anything. The lock is released when this script exits.
take_deploy_lock() {
    mkdir -p "$DEPLOY_ROOT"
    exec 9>"$DEPLOY_ROOT/deploy.lock"
    if ! flock -n 9; then
        echo "deploy: another deploy is running" >&2
        exit 75
    fi
}

if [ "${1:-}" = "--rollback" ]; then
    take_deploy_lock
    rollback
    exit 0
fi
if [ "${1:-}" = "-h" ] || [ "${1:-}" = "--help" ]; then
    sed -n '2,16p' "$0"
    exit 0
fi
take_deploy_lock

REF="${1:-hermes}"
command -v dotnet >/dev/null 2>&1 || die "dotnet SDK not found in PATH"
command -v git >/dev/null 2>&1 || die "git not found in PATH"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SRC_REPO="$(git -C "$SCRIPT_DIR" rev-parse --show-toplevel)"
REPO_URL="${MUD_REPO_URL:-$(git -C "$SRC_REPO" remote get-url origin)}"

mkdir -p "$RELEASES"
BUILD_DIR="$(mktemp -d "$DEPLOY_ROOT/build.XXXXXX")"
# A failed build, or a module that does not describe, must not leave a half-built <release>.partial next to the releases (rollback and prune list that directory).
trap 'rm -rf "$BUILD_DIR" "${RELEASE_DIR:-/nonexistent}.partial"' EXIT

echo "Fetching $REF from $REPO_URL into clean build directory"
git -C "$BUILD_DIR" init -q
git -C "$BUILD_DIR" fetch -q --depth 1 "$REPO_URL" "$REF"
git -C "$BUILD_DIR" checkout -q --detach FETCH_HEAD
SHA="$(git -C "$BUILD_DIR" rev-parse --short=10 HEAD)"
RELEASE_ID="$(date -u +%Y%m%d-%H%M%S)-$SHA"
RELEASE_DIR="$RELEASES/$RELEASE_ID"
[ ! -e "$RELEASE_DIR" ] || die "release $RELEASE_ID already exists"

echo "Publishing $SHA"
# MUD.PlanarRealms is not referenced by MUD.Main, so it is published too; its DLL must sit
# next to MUD.Main for the content scan (see specs/CONFIGURATION.md).
dotnet publish "$BUILD_DIR/MUD.Main/MUD.Main.csproj" -c Release -o "$RELEASE_DIR.partial" 9>&-
dotnet publish "$BUILD_DIR/MUD.PlanarRealms/MUD.PlanarRealms.csproj" -c Release -o "$RELEASE_DIR.partial" 9>&-
# The website goes in the web/ subdirectory: it has its own dependency set, which must not
# mix with the game's files at the release root (the game unit runs current/MUD.Main).
dotnet publish "$BUILD_DIR/MUD.Web/MUD.Web.csproj" -c Release -o "$RELEASE_DIR.partial/web" 9>&-
# The telnet host (phase 7) goes in the telnet/ subdirectory for the same reason: the planar-realms-telnet unit runs current/telnet/MUD.Telnet.Host.
dotnet publish "$BUILD_DIR/MUD.Telnet.Host/MUD.Telnet.Host.csproj" -c Release -o "$RELEASE_DIR.partial/telnet" 9>&-
# Modules (specs/MODULES.md, DEPLOYMENT.md "Modules"): core scans <release>/modules/<name>/<name>. Every MUD.Modules.* project except
# MUD.Modules.Sdk whose OutputType is Exe is a module, so a new module needs no edit here. The folder (and the executable) is the
# project's AssemblyName. Which modules core starts is ModuleHost:EnabledModules, not this script: every module is published.
MODULE_NAMES=()
for proj in "$BUILD_DIR"/MUD.Modules.*/MUD.Modules.*.csproj; do
    [ -f "$proj" ] || continue
    proj_name="$(basename "$proj" .csproj)"
    [ "$proj_name" != "MUD.Modules.Sdk" ] || continue
    grep -q '<OutputType>Exe</OutputType>' "$proj" || continue
    mod="$(sed -n 's|.*<AssemblyName>\(.*\)</AssemblyName>.*|\1|p' "$proj" | tr -d '\r' | head -n 1)"
    [ -n "$mod" ] || mod="$(echo "${proj_name#MUD.Modules.}" | tr '[:upper:]' '[:lower:]')"
    dotnet publish "$proj" -c Release -o "$RELEASE_DIR.partial/modules/$mod" 9>&-
    MODULE_NAMES+=("$mod")
done

# Each module must have its executable and must describe itself with the host's dotnet before the release can go live (a module that
# cannot is a failed deploy: core would only log it and start without the module).
DESCRIBE_DOTNET_ROOT="${DOTNET_ROOT:-$(dirname "$(readlink -f "$(command -v dotnet)")")}"
for mod in ${MODULE_NAMES[@]+"${MODULE_NAMES[@]}"}; do
    exe="$RELEASE_DIR.partial/modules/$mod/$mod"
    [ -f "$exe" ] && [ -x "$exe" ] || die "module '$mod' publish produced no executable modules/$mod/$mod"
    desc="$(DOTNET_ROOT="$DESCRIBE_DOTNET_ROOT" timeout 30 "$exe" --describe 2>&1)" \
        || die "module '$mod' did not describe itself ('modules/$mod/$mod --describe' failed): $desc"
    if command -v python3 >/dev/null 2>&1; then
        printf '%s' "$desc" | python3 -c 'import json,sys; d=json.load(sys.stdin); assert isinstance(d,dict) and d.get("name")==sys.argv[1], "name is not "+sys.argv[1]' "$mod" 2>/dev/null \
            || die "module '$mod' --describe did not print valid JSON naming '$mod': $desc"
    else
        printf '%s' "$desc" | grep -q "\"name\" *: *\"$mod\"" || die "module '$mod' --describe did not name '$mod': $desc"
    fi
done
if [ "${#MODULE_NAMES[@]}" -gt 0 ]; then
    echo "Published modules (${#MODULE_NAMES[@]}): ${MODULE_NAMES[*]}"
else
    echo "Published modules: none found"
fi

[ -x "$RELEASE_DIR.partial/MUD.Main" ] || [ -f "$RELEASE_DIR.partial/MUD.Main.dll" ] \
    || die "publish produced no MUD.Main"
[ -f "$RELEASE_DIR.partial/MUD.PlanarRealms.dll" ] || die "publish produced no MUD.PlanarRealms.dll"
[ -f "$RELEASE_DIR.partial/web/MUD.Web.dll" ] || die "publish produced no web/MUD.Web.dll"
[ -f "$RELEASE_DIR.partial/telnet/MUD.Telnet.Host.dll" ] || die "publish produced no telnet/MUD.Telnet.Host.dll"
echo "$REF $SHA" > "$RELEASE_DIR.partial/RELEASE"
mv "$RELEASE_DIR.partial" "$RELEASE_DIR"

PREVIOUS=""
if [ -L "$CURRENT" ]; then PREVIOUS="$(readlink -f "$CURRENT")"; fi

switch_to "$RELEASE_DIR"
echo "current -> $RELEASE_DIR"
if ! restart_service; then
    echo "deploy: service restart failed" >&2
    if [ -n "$PREVIOUS" ]; then
        echo "deploy: restoring previous release $PREVIOUS" >&2
        switch_to "$PREVIOUS"
        restart_service || echo "deploy: restart of previous release also failed; check journalctl --user -u $SERVICE" >&2
    fi
    exit 1
fi
if ! restart_telnet_service; then
    echo "deploy: telnet service restart failed" >&2
    if [ -n "$PREVIOUS" ]; then
        echo "deploy: restoring previous release $PREVIOUS" >&2
        switch_to "$PREVIOUS"
        restart_service || echo "deploy: restart of previous release also failed; check journalctl --user -u $SERVICE" >&2
        restart_telnet_service || echo "deploy: restart of $TELNET_SERVICE on previous release failed; check journalctl --user -u $TELNET_SERVICE" >&2
    fi
    exit 1
fi
if ! restart_web_service; then
    echo "deploy: web service restart failed" >&2
    if [ -n "$PREVIOUS" ]; then
        echo "deploy: restoring previous release $PREVIOUS" >&2
        switch_to "$PREVIOUS"
        restart_service || echo "deploy: restart of previous release also failed; check journalctl --user -u $SERVICE" >&2
        restart_telnet_service || echo "deploy: restart of $TELNET_SERVICE on previous release failed; check journalctl --user -u $TELNET_SERVICE" >&2
        restart_web_service || echo "deploy: restart of $WEB_SERVICE on previous release failed; check journalctl --user -u $WEB_SERVICE" >&2
    fi
    exit 1
fi

# Prune old releases, always keeping the current and previous ones.
[ "$KEEP" -ge 2 ] || KEEP=2
CUR_REAL="$(readlink -f "$CURRENT")"
COUNT=0
while IFS= read -r d; do
    COUNT=$((COUNT + 1))
    if [ "$COUNT" -gt "$KEEP" ] && [ "$d" != "$CUR_REAL" ] && [ "$d" != "$PREVIOUS" ]; then
        rm -rf "$d"
    fi
done < <(find "$RELEASES" -mindepth 1 -maxdepth 1 -type d -name '2*' | sort -r)

echo "Deployed $RELEASE_ID (previous: ${PREVIOUS:-none})."
print_rollback
