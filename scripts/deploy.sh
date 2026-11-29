#!/usr/bin/env bash
# Deploy Planar Realms (MUD.Main), the telnet host (MUD.Telnet.Host) and the website (MUD.Web) as one versioned
# release and restart the user services (the web and telnet units only if they are enabled).
#
# Usage: scripts/deploy.sh [ref]                                  everything (default ref: hermes), exactly as before
#        scripts/deploy.sh <ref> --component core|web|module:<name>|modules:<a>,<b>   build ONLY that component (or those modules in one pass), carry the rest over, restart what it needs
#        scripts/deploy.sh <ref> [--component C] --build-only     build and verify into a new release folder; do NOT switch or restart
#        scripts/deploy.sh --cutover <release id>                 switch `current` to a built release and restart what its build needs
#        scripts/deploy.sh --rollback                             switch back to the previous release
#
# A component deploy fetches <ref> afresh, hard-links (cp -al) the current release into a NEW release folder, rebuilds the one component in
# it, writes manifest.json (the new component's entry, every other entry unchanged) and then switches. What is restarted: core -> planar-realms
# and planar-realms-telnet; web -> planar-realms-web only; module:<name> -> nothing (core hands the module over, specs/MODULES.md).
# --build-only prints "BUILT_RELEASE <id>"; pass that id to --cutover later (the website counts down between the two).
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
# Records: <release>/manifest.json (schema 1) and the RELEASE file; operations.json in the deploy root (specs/DEPLOYMENT.md "Deploy records").
set -euo pipefail

DEPLOY_ROOT="${MUD_DEPLOY_ROOT:-$HOME/.local/share/mud}"
SERVICE="${MUD_SERVICE:-planar-realms}"
WEB_SERVICE="${MUD_WEB_SERVICE:-planar-realms-web}"
TELNET_SERVICE="${MUD_TELNET_SERVICE:-planar-realms-telnet}"
KEEP="${MUD_KEEP_RELEASES:-5}"
RELEASES="$DEPLOY_ROOT/releases"
CURRENT="$DEPLOY_ROOT/current"
LIB_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/lib"

# shellcheck source=lib/source-tree.sh
. "$LIB_DIR/source-tree.sh"
# shellcheck source=lib/ops.sh
. "$LIB_DIR/ops.sh"

die() { echo "deploy: $*" >&2; exit 1; }

# ---- arguments (nothing here reaches a path or a command except through the checks below) ----
REF=""
COMPONENT="all"
BUILD_ONLY=0
CUTOVER_ID=""
DO_ROLLBACK=0
while [ $# -gt 0 ]; do
    case "$1" in
        --rollback) DO_ROLLBACK=1 ;;
        -h|--help) sed -n '2,23p' "$0"; exit 0 ;;
        --build-only) BUILD_ONLY=1 ;;
        --component) shift; [ $# -gt 0 ] || die "--component needs a value"; COMPONENT="$1" ;;
        --cutover) shift; [ $# -gt 0 ] || die "--cutover needs a release id"; CUTOVER_ID="$1" ;;
        -*) die "unknown option '$1'" ;;
        *) [ -z "$REF" ] || die "unexpected argument '$1'"; REF="$1" ;;
    esac
    shift
done
case "$COMPONENT" in
    all|core|web) ;;
    module:*) [[ "${COMPONENT#module:}" =~ ^[a-z0-9_]+$ ]] || die "bad module name in --component" ;;
    modules:*)
        # Several modules in ONE build pass and ONE release folder (the Modules page's "Update all"): modules:<a>,<b>,... each name checked.
        [[ "${COMPONENT#modules:}" =~ ^[a-z0-9_]+(,[a-z0-9_]+){0,19}$ ]] || die "bad module list in --component" ;;
    *) die "--component must be all, core, web, module:<name> or modules:<a>,<b>" ;;
esac
if [ -n "$CUTOVER_ID" ]; then
    [[ "$CUTOVER_ID" =~ ^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}$ ]] || die "bad release id for --cutover"
    [ "$BUILD_ONLY" -eq 0 ] && [ "$COMPONENT" = "all" ] && [ -z "$REF" ] || die "--cutover takes no other arguments"
fi
if [ "$DO_ROLLBACK" -eq 1 ] && { [ -n "$REF" ] || [ -n "$CUTOVER_ID" ] || [ "$BUILD_ONLY" -eq 1 ] || [ "$COMPONENT" != "all" ]; }; then
    die "--rollback takes no other arguments"
fi
[ -n "$REF" ] || REF="hermes"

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
    done < <(find "$RELEASES" -mindepth 1 -maxdepth 1 -type d -name '2*' ! -name '*.partial' | sort -r)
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

# ---- records ----
CUR_OP=""
cleanup() {
    local rc=$?
    # An operation still running when the script ends is a failed one (die, set -e or a signal).
    if [ -n "$CUR_OP" ] && [ "$rc" -ne 0 ]; then ops_update "$CUR_OP" failed "deploy.sh exited $rc"; fi
    rm -rf "${BUILD_DIR:-/nonexistent}" "${RELEASE_DIR:-/nonexistent}.partial"
}
trap cleanup EXIT

# <manifest dir> <components|modules> <key> -> the commit (or empty)
manifest_commit() {
    command -v python3 >/dev/null 2>&1 || return 0
    python3 -I -c 'import json,sys
try:
    d=json.load(open(sys.argv[1]+"/manifest.json")).get(sys.argv[2],{}).get(sys.argv[3],{})
    print(d.get("commit",""))
except Exception:
    pass' "$1" "$2" "$3" 2>/dev/null || true
}

# The manifest's "built" value (what the release's build rebuilt); "all" when it cannot be read.
manifest_built() {
    local built=""
    if command -v python3 >/dev/null 2>&1 && [ -f "$1/manifest.json" ]; then
        built="$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]+"/manifest.json")).get("built","all"))' "$1" 2>/dev/null || true)"
    fi
    case "$built" in all|core|web|module:*|modules:*) echo "$built" ;; *) echo all ;; esac
}

# The manifest's "basedOn" release id ("" when none or unreadable).
manifest_based_on() {
    [ -f "$1/manifest.json" ] || return 0
    command -v python3 >/dev/null 2>&1 || return 0
    python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]+"/manifest.json")).get("basedOn",""))' "$1" 2>/dev/null || true
}

# Which units a build of <built> restarts: "all", "core" (service + telnet), "web" or "none".
restart_set() {
    case "$1" in
        all) echo all ;;
        core) echo core ;;
        web) echo web ;;
        *) echo none ;;
    esac
}

restart_set_units() { # <set> : restarts the units of the set, stops at the first failure
    case "$1" in
        all) restart_service && restart_telnet_service && restart_web_service ;;
        core) restart_service && restart_telnet_service ;;
        web) restart_web_service ;;
        *) return 0 ;;
    esac
}

# <release dir> <built>: switch and restart; a restart failure restores the previous release (exit 1), as before.
cutover() {
    local target="$1" built="$2" rset previous=""
    rset="$(restart_set "$built")"
    if [ -L "$CURRENT" ]; then previous="$(readlink -f "$CURRENT")"; fi
    PREVIOUS="$previous"
    ops_begin "$built" cutover switch "$(manifest_commit "$previous" components core)" "$(manifest_commit "$target" components core)" ""
    CUR_OP="$OPS_ID"
    switch_to "$target"
    echo "current -> $target"
    if ! restart_set_units "$rset"; then
        echo "deploy: service restart failed" >&2
        if [ -n "$previous" ]; then
            echo "deploy: restoring previous release $previous" >&2
            switch_to "$previous"
            restart_set_units "$rset" || echo "deploy: restart of previous release also failed; check journalctl --user -u $SERVICE" >&2
        fi
        exit 1
    fi
    ops_update "$CUR_OP" ok "switched to $(basename "$target"), restarted: $rset"
    CUR_OP=""
}

# Releases still in use must never be pruned: the current and previous ones, and any release a running/*.json or running/modules/*.json
# record names (what the world is actually running, specs/DEPLOYMENT.md "Deploy records"). Without python3 nothing is pruned.
protected_releases() {
    command -v python3 >/dev/null 2>&1 || return 1
    python3 -I - "$DEPLOY_ROOT/running" <<'PY'
import glob, json, os, sys
root = sys.argv[1]
for pattern in (os.path.join(root, '*.json'), os.path.join(root, 'modules', '*.json')):
    for path in glob.glob(pattern):
        try:
            with open(path) as f:
                rel = json.load(f).get('release', '')
        except Exception:
            continue
        rel = os.path.basename(str(rel).rstrip('/'))
        if rel and rel not in ('.', '..'):
            print(rel)
PY
}

prune_releases() {
    [ "$KEEP" -ge 2 ] || KEEP=2
    local protected cur_real count=0 d
    if ! protected="$(protected_releases)"; then echo "deploy: python3 not found; not pruning old releases"; return 0; fi
    cur_real="$(readlink -f "$CURRENT")"
    while IFS= read -r d; do
        count=$((count + 1))
        if [ "$count" -gt "$KEEP" ] && [ "$d" != "$cur_real" ] && [ "$d" != "${PREVIOUS:-}" ] \
            && ! printf '%s\n' "$protected" | grep -qxF "$(basename "$d")"; then
            rm -rf "$d"
        fi
    done < <(find "$RELEASES" -mindepth 1 -maxdepth 1 -type d -name '2*' ! -name '*.partial' | sort -r)
}

# ---- modes that do not build ----
if [ "$DO_ROLLBACK" -eq 1 ]; then
    take_deploy_lock
    rollback
    exit 0
fi

take_deploy_lock
ops_init "$DEPLOY_ROOT"
PREVIOUS=""

if [ -n "$CUTOVER_ID" ]; then
    TARGET="$RELEASES/$CUTOVER_ID"
    [ -d "$TARGET" ] || die "release $CUTOVER_ID does not exist"
    [ -f "$TARGET/MUD.Main.dll" ] || [ -x "$TARGET/MUD.Main" ] || die "release $CUTOVER_ID is not a complete release"
    [ "$(readlink -f "$CURRENT" 2>/dev/null || true)" != "$(readlink -f "$TARGET")" ] || die "release $CUTOVER_ID is already current"
    T_BUILT="$(manifest_built "$TARGET")"
    if [ "$T_BUILT" != "all" ]; then
        # A component build carries the other components over from the release that was current when it was built. If current moved since,
        # switching would silently undo that deploy.
        T_BASE="$(manifest_based_on "$TARGET")"
        if [ -z "$T_BASE" ] || [ "$T_BASE" != "$(basename "$(readlink -f "$CURRENT" 2>/dev/null || true)")" ]; then
            ops_begin "$T_BUILT" cutover switch "" "" ""
            ops_update "$OPS_ID" failed "release was built on an older release; build again"
            die "release was built on an older release; build again"
        fi
    fi
    cutover "$TARGET" "$T_BUILT"
    prune_releases
    echo "Deployed $CUTOVER_ID (previous: ${PREVIOUS:-none})."
    print_rollback
    exit 0
fi

command -v dotnet >/dev/null 2>&1 || die "dotnet SDK not found in PATH"
command -v git >/dev/null 2>&1 || die "git not found in PATH"
command -v python3 >/dev/null 2>&1 || die "python3 not found in PATH (needed for the release manifest)"

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SRC_REPO="$(git -C "$SCRIPT_DIR" rev-parse --show-toplevel)"
REPO_URL="${MUD_REPO_URL:-$(git -C "$SRC_REPO" remote get-url origin)}"

BASE_DIR=""
if [ "$COMPONENT" != "all" ]; then
    [ -L "$CURRENT" ] || die "no current release to base a component deploy on"
    BASE_DIR="$(readlink -f "$CURRENT")"
    BASED_ON="$(basename "$BASE_DIR")"
    [ -d "$BASE_DIR" ] || die "the current release folder is missing"
fi

mkdir -p "$RELEASES"
BUILD_DIR="$(mktemp -d "$DEPLOY_ROOT/build.XXXXXX")"
# trap (cleanup): a failed build, or a module that does not describe, must not leave a half-built <release>.partial next to the releases.

ops_begin "$COMPONENT" build fetch "" "" ""
CUR_OP="$OPS_ID"

echo "Fetching $REF from $REPO_URL into clean build directory"
git -C "$BUILD_DIR" init -q
git -C "$BUILD_DIR" fetch -q --depth 1 "$REPO_URL" "$REF"
git -C "$BUILD_DIR" checkout -q --detach FETCH_HEAD
COMMIT="$(git -C "$BUILD_DIR" rev-parse HEAD)"
SHA="$(git -C "$BUILD_DIR" rev-parse --short=10 HEAD)"
RELEASE_ID="$(date -u +%Y%m%d-%H%M%S)-$SHA"
RELEASE_DIR="$RELEASES/$RELEASE_ID"
[ ! -e "$RELEASE_DIR" ] || die "release $RELEASE_ID already exists"
PARTIAL="$RELEASE_DIR.partial"
ops_update "$CUR_OP" running "building $COMPONENT at $SHA" "$COMMIT"

# Every executable carries its own build stamp (branch+commit), read back by MUD.Core's BuildStamp / the SDK's BuildStamp. Global properties
# reach the referenced projects, so the libraries carry it too; the entry assembly's value is the one that is reported.
STAMP_ARGS=("-p:InformationalVersion=$REF+$COMMIT" "-p:IncludeSourceRevisionInInformationalVersion=false")

publish() { # <project> <output dir>
    dotnet publish "$1" -c Release -o "$2" "${STAMP_ARGS[@]}" 9>&-
}

# Module projects at this commit: every MUD.Modules.* project except MUD.Modules.Sdk whose OutputType is Exe. The name is the AssemblyName,
# else the lower-cased project suffix (the folder core scans is modules/<name>/<name>).
ALL_MODULES=()      # module names
MODULE_PROJECTS=()  # "<name>|<project folder name>" (same order)
for proj in "$BUILD_DIR"/MUD.Modules.*/MUD.Modules.*.csproj; do
    [ -f "$proj" ] || continue
    proj_name="$(basename "$proj" .csproj)"
    [ "$proj_name" != "MUD.Modules.Sdk" ] || continue
    grep -q '<OutputType>Exe</OutputType>' "$proj" || continue
    mod="$(sed -n 's|.*<AssemblyName>\(.*\)</AssemblyName>.*|\1|p' "$proj" | tr -d '\r' | head -n 1)"
    [ -n "$mod" ] || mod="$(echo "${proj_name#MUD.Modules.}" | tr '[:upper:]' '[:lower:]')"
    ALL_MODULES+=("$mod")
    MODULE_PROJECTS+=("$mod|$proj_name")
done

module_project_dir() { # <name> -> project folder name (empty when there is none)
    local pair
    for pair in ${MODULE_PROJECTS[@]+"${MODULE_PROJECTS[@]}"}; do
        if [ "${pair%%|*}" = "$1" ]; then echo "${pair#*|}"; return 0; fi
    done
    return 0
}

# Each module must have its executable and must describe itself with the host's dotnet before the release can go live (a module that
# cannot is a failed deploy: core would only log it and start without the module).
DESCRIBE_DOTNET_ROOT="${DOTNET_ROOT:-$(dirname "$(readlink -f "$(command -v dotnet)")")}"
describe_check() { # <module name>
    local mod="$1" exe desc
    exe="$PARTIAL/modules/$mod/$mod"
    [ -f "$exe" ] && [ -x "$exe" ] || die "module '$mod' publish produced no executable modules/$mod/$mod"
    desc="$(DOTNET_ROOT="$DESCRIBE_DOTNET_ROOT" timeout 30 "$exe" --describe 2>&1)" \
        || die "module '$mod' did not describe itself ('modules/$mod/$mod --describe' failed): $desc"
    if command -v python3 >/dev/null 2>&1; then
        printf '%s' "$desc" | python3 -c 'import json,sys; d=json.load(sys.stdin); assert isinstance(d,dict) and d.get("name")==sys.argv[1], "name is not "+sys.argv[1]' "$mod" 2>/dev/null \
            || die "module '$mod' --describe did not print valid JSON naming '$mod': $desc"
    else
        printf '%s' "$desc" | grep -q "\"name\" *: *\"$mod\"" || die "module '$mod' --describe did not name '$mod': $desc"
    fi
}

ENTRIES=()          # manifest entries for what THIS build made: key=<commit>:<sourceTree>
add_entry() { ENTRIES+=("$1=$COMMIT:$(source_tree "$BUILD_DIR" "$COMMIT" "$2")"); }

case "$COMPONENT" in
    all)
        echo "Publishing $SHA"
        # MUD.PlanarRealms is not referenced by MUD.Main, so it is published too; its DLL must sit
        # next to MUD.Main for the content scan (see specs/CONFIGURATION.md).
        publish "$BUILD_DIR/MUD.Main/MUD.Main.csproj" "$PARTIAL"
        publish "$BUILD_DIR/MUD.PlanarRealms/MUD.PlanarRealms.csproj" "$PARTIAL"
        # The website goes in the web/ subdirectory: it has its own dependency set, which must not
        # mix with the game's files at the release root (the game unit runs current/MUD.Main).
        publish "$BUILD_DIR/MUD.Web/MUD.Web.csproj" "$PARTIAL/web"
        # The telnet host (phase 7) goes in the telnet/ subdirectory for the same reason: the planar-realms-telnet unit runs current/telnet/MUD.Telnet.Host.
        publish "$BUILD_DIR/MUD.Telnet.Host/MUD.Telnet.Host.csproj" "$PARTIAL/telnet"
        # Modules (specs/MODULES.md, DEPLOYMENT.md "Modules"): core scans <release>/modules/<name>/<name>. A new module needs no edit here.
        # Which modules core starts is ModuleHost:EnabledModules, not this script: every module is published.
        for pair in ${MODULE_PROJECTS[@]+"${MODULE_PROJECTS[@]}"}; do
            publish "$BUILD_DIR/${pair#*|}/${pair#*|}.csproj" "$PARTIAL/modules/${pair%%|*}"
        done
        for mod in ${ALL_MODULES[@]+"${ALL_MODULES[@]}"}; do describe_check "$mod"; done
        if [ "${#ALL_MODULES[@]}" -gt 0 ]; then
            echo "Published modules (${#ALL_MODULES[@]}): ${ALL_MODULES[*]}"
        else
            echo "Published modules: none found"
        fi
        add_entry core core
        add_entry web web
        add_entry telnet telnet
        for pair in ${MODULE_PROJECTS[@]+"${MODULE_PROJECTS[@]}"}; do add_entry "module:${pair%%|*}" "module:${pair#*|}"; done
        ;;
    *)
        echo "Component deploy ($COMPONENT): linking $(basename "$BASE_DIR") into $RELEASE_ID"
        cp -al "$BASE_DIR" "$PARTIAL"
        # These files are hard links into the base release: replace them, never write through them.
        rm -f "$PARTIAL/RELEASE" "$PARTIAL/manifest.json"
        case "$COMPONENT" in
            core)
                echo "Publishing core $SHA"
                CORE_TMP="$BUILD_DIR/core-out"
                publish "$BUILD_DIR/MUD.Main/MUD.Main.csproj" "$CORE_TMP"
                publish "$BUILD_DIR/MUD.PlanarRealms/MUD.PlanarRealms.csproj" "$CORE_TMP"
                # Everything at the release root except the other components' folders is core's.
                find "$PARTIAL" -mindepth 1 -maxdepth 1 ! -name web ! -name telnet ! -name modules -exec rm -rf {} +
                cp -a "$CORE_TMP/." "$PARTIAL/"
                add_entry core core
                ;;
            web)
                echo "Publishing web $SHA"
                rm -rf "$PARTIAL/web"
                publish "$BUILD_DIR/MUD.Web/MUD.Web.csproj" "$PARTIAL/web"
                add_entry web web
                ;;
            module:*)
                mod="${COMPONENT#module:}"
                proj_dir="$(module_project_dir "$mod")"
                [ -n "$proj_dir" ] || die "module '$mod' does not exist in $REF"
                echo "Publishing module $mod $SHA"
                rm -rf "$PARTIAL/modules/$mod"
                mkdir -p "$PARTIAL/modules"
                publish "$BUILD_DIR/$proj_dir/$proj_dir.csproj" "$PARTIAL/modules/$mod"
                describe_check "$mod"
                add_entry "module:$mod" "module:$proj_dir"
                ;;
            modules:*)
                # One pass over several modules: every name must exist in $REF, all are published, then all must describe; one failure fails the lot
                # (nothing is switched, the .partial folder is removed by the exit trap).
                IFS=',' read -r -a MOD_NAMES <<< "${COMPONENT#modules:}"
                mkdir -p "$PARTIAL/modules"
                for mod in "${MOD_NAMES[@]}"; do
                    proj_dir="$(module_project_dir "$mod")"
                    [ -n "$proj_dir" ] || die "module '$mod' does not exist in $REF"
                    echo "Publishing module $mod $SHA"
                    rm -rf "$PARTIAL/modules/$mod"
                    publish "$BUILD_DIR/$proj_dir/$proj_dir.csproj" "$PARTIAL/modules/$mod"
                done
                for mod in "${MOD_NAMES[@]}"; do
                    describe_check "$mod"
                    add_entry "module:$mod" "module:$(module_project_dir "$mod")"
                done
                ;;
        esac
        ;;
esac

[ -x "$PARTIAL/MUD.Main" ] || [ -f "$PARTIAL/MUD.Main.dll" ] || die "publish produced no MUD.Main"
[ -f "$PARTIAL/MUD.PlanarRealms.dll" ] || die "publish produced no MUD.PlanarRealms.dll"
[ -f "$PARTIAL/web/MUD.Web.dll" ] || die "publish produced no web/MUD.Web.dll"
[ -f "$PARTIAL/telnet/MUD.Telnet.Host.dll" ] || die "publish produced no telnet/MUD.Telnet.Host.dll"
echo "$REF $SHA" > "$PARTIAL/RELEASE"
python3 -I "$LIB_DIR/manifest.py" "$PARTIAL/manifest.json" "$REF" "$RELEASE_ID" "${BASED_ON:--}" "$COMPONENT" "${BASE_DIR:--}" "${ENTRIES[@]}"
mv "$PARTIAL" "$RELEASE_DIR"
ops_update "$CUR_OP" ok "built $RELEASE_ID" "$COMMIT"
CUR_OP=""
echo "Built release $RELEASE_ID ($COMPONENT)"

if [ "$BUILD_ONLY" -eq 1 ]; then
    echo "BUILT_RELEASE $RELEASE_ID"
    echo "Not switched and nothing restarted (--build-only). To go live:  $0 --cutover $RELEASE_ID"
    exit 0
fi

cutover "$RELEASE_DIR" "$COMPONENT"

# Prune old releases, always keeping the current and previous ones and every release a running record still names.
prune_releases

echo "Deployed $RELEASE_ID (previous: ${PREVIOUS:-none})."
print_rollback
