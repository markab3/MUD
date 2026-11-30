#!/usr/bin/env bash
# Tests scripts/deploy.sh component deploys, --build-only / --cutover, the manifest, the operations record and pruning, against a TEMP deploy
# root, a temp git repository and fakes (dotnet, systemctl) on PATH. Nothing here touches ~/.local/share/mud, systemd or the network.
# Run: scripts/tests/deploy-components-test.sh        Needs: bash, git, python3, flock.
set -uo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
SCRIPTS="$(cd "$HERE/.." && pwd)"
T="$(mktemp -d "${TMPDIR:-/tmp}/deploy-components-test.XXXXXX")"
FAILS=0; PASSES=0
trap 'rm -rf "$T"' EXIT
ok()   { PASSES=$((PASSES + 1)); echo "  ok   $1"; }
fail() { FAILS=$((FAILS + 1)); echo "  FAIL $1"; }
check() { local d="$1"; shift; if "$@" >/dev/null 2>&1; then ok "$d"; else fail "$d"; fi; }
eq() { if [ "$2" = "$3" ]; then ok "$1"; else fail "$1 (expected '$3', got '$2')"; fi; }

# ---- fakes ----
BIN="$T/bin"; mkdir -p "$BIN"
cat > "$BIN/systemctl" <<'EOF'
#!/usr/bin/env bash
verb="$2"; unit="${3:-}"
echo "$verb $unit" >> "$FAKE_STATE/systemctl.log"
case "$verb" in
  is-enabled) exit 0 ;;
  restart) [ -f "$FAKE_STATE/restart-fails" ] && [ "$unit" = "$(cat "$FAKE_STATE/restart-fails")" ] && exit 1; exit 0 ;;
esac
exit 0
EOF
cat > "$BIN/dotnet" <<'EOF'
#!/usr/bin/env bash
# fake: dotnet publish <proj> -c Release -o <dir> -p:InformationalVersion=<branch+commit> ...  Records what was published and the stamp.
proj=""; out=""; stamp=""
while [ $# -gt 0 ]; do
  case "$1" in publish) proj="$2" ;; -o) out="$2" ;; -p:InformationalVersion=*) stamp="${1#-p:InformationalVersion=}" ;; esac
  shift
done
mkdir -p "$out"
echo "$(basename "$proj") $out" >> "$FAKE_STATE/publish.log"
case "$out" in
  */modules/*)
    n="$(basename "$out")"
    if [ -f "$FAKE_STATE/bad-module" ] && [ "$(cat "$FAKE_STATE/bad-module")" = "$n" ]; then
      printf '#!/usr/bin/env bash\necho "not json"\n' > "$out/$n"
    else
      printf '#!/usr/bin/env bash\n[ "$1" = "--describe" ] && echo '"'"'{"name":"%s","version":"1.0.0","contract_version":1,"required":false}'"'"'\n' "$n" > "$out/$n"
    fi
    chmod +x "$out/$n"; echo "$stamp" > "$out/stamp.txt" ;;
  */web) : > "$out/MUD.Web.dll"; echo "$stamp" > "$out/stamp.txt" ;;
  */telnet) : > "$out/MUD.Telnet.Host.dll"; echo "$stamp" > "$out/stamp.txt" ;;
  *) case "$proj" in *PlanarRealms*) : > "$out/MUD.PlanarRealms.dll" ;; *) : > "$out/MUD.Main.dll"; echo "$stamp" > "$out/stamp.txt" ;; esac ;;
esac
exit 0
EOF
chmod +x "$BIN"/*
export FAKE_STATE="$T/state"; mkdir -p "$FAKE_STATE"
export PATH="$BIN:$PATH"

# ---- a temp repository shaped like the real one ----
REPO="$T/repo"; mkdir -p "$REPO/scripts"
cp "$SCRIPTS/deploy.sh" "$REPO/scripts/deploy.sh"; cp -r "$SCRIPTS/lib" "$REPO/scripts/lib"
for d in MUD.Main MUD.PlanarRealms MUD.Core MUD.Web MUD.Telnet MUD.Telnet.Host MUD.CoreApi MUD.Data MUD.Contracts MUD.Modules.Sdk; do mkdir -p "$REPO/$d"; echo "$d v1" > "$REPO/$d/file.txt"; done
for pair in "Alpha:alpha" "Beta:beta"; do
    IFS=: read -r pn an <<< "$pair"; mkdir -p "$REPO/MUD.Modules.$pn"
    echo "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><OutputType>Exe</OutputType><AssemblyName>$an</AssemblyName></PropertyGroup></Project>" > "$REPO/MUD.Modules.$pn/MUD.Modules.$pn.csproj"
done
git_(){ git -C "$REPO" -c user.email=t@t -c user.name=t "$@"; }
git_ init -q -b hermes && git_ add -A && git_ commit -q -m init && git_ remote add origin "$REPO"
export MUD_REPO_URL="$REPO"
DEPLOY="$REPO/scripts/deploy.sh"
commit_change() { echo "$2 $RANDOM" >> "$REPO/$1/file.txt"; git_ add -A; git_ commit -q -m "change $1"; }
head_sha() { git_ rev-parse HEAD; }
jget() { python3 -I -c 'import json,sys; d=json.load(open(sys.argv[1])); 
for k in sys.argv[2].split("."): d=d[k]
print(d)' "$1" "$2"; }
curname() { basename "$(readlink -f "$ROOT/current")"; }
rel_count() { find "$ROOT/releases" -mindepth 1 -maxdepth 1 -type d | wc -l; }
restarts() { grep '^restart' "$FAKE_STATE/systemctl.log" 2>/dev/null | awk '{print $2}' | tr '\n' ' '; }
newroot() { ROOT="$T/root-$1"; rm -rf "$ROOT"; mkdir -p "$ROOT"; export MUD_DEPLOY_ROOT="$ROOT"; rm -f "$FAKE_STATE"/*; : > "$FAKE_STATE/systemctl.log"; : > "$FAKE_STATE/publish.log"; }

echo "== full deploy writes the manifest and the stamp"
newroot full
"$REPO/scripts/deploy.sh" hermes >"$T/out" 2>&1; eq "full deploy succeeds" "$?" 0
M="$ROOT/current/manifest.json"
eq "manifest schema" "$(jget "$M" schema)" 1
eq "manifest branch" "$(jget "$M" branch)" hermes
eq "manifest has a full commit for core" "$(jget "$M" components.core.commit)" "$(head_sha)"
check "manifest has builtAt" bash -c "grep -q '\"builtAt\": \"20' '$M'"
check "manifest lists web and telnet" bash -c "python3 -I -c 'import json; d=json.load(open(\"$M\"))[\"components\"]; assert \"web\" in d and \"telnet\" in d'"
eq "manifest lists both modules" "$(python3 -I -c 'import json,sys; print(" ".join(sorted(json.load(open(sys.argv[1]))["modules"])))' "$M")" "alpha beta"
eq "manifest mode 600" "$(stat -c %a "$M")" 600
check "RELEASE file kept" bash -c "grep -q '^hermes ' '$ROOT/current/RELEASE'"
check "every executable got the stamp" bash -c "grep -qx 'hermes+$(head_sha)' '$ROOT/current/stamp.txt' && grep -qx 'hermes+$(head_sha)' '$ROOT/current/web/stamp.txt' && grep -qx 'hermes+$(head_sha)' '$ROOT/current/telnet/stamp.txt' && grep -qx 'hermes+$(head_sha)' '$ROOT/current/modules/alpha/stamp.txt'"
eq "all three units restarted" "$(restarts)" "planar-realms planar-realms-telnet planar-realms-web "
# source trees: core excludes web, telnet and modules; changing a module leaves core's tree alone
CORE_TREE1="$(jget "$M" components.core.sourceTree)"; ALPHA_TREE1="$(jget "$M" modules.alpha.sourceTree)"; BETA_TREE1="$(jget "$M" modules.beta.sourceTree)"; WEB_TREE1="$(jget "$M" components.web.sourceTree)"
check "sourceTrees are 40 hex" bash -c "[[ '$CORE_TREE1' =~ ^[0-9a-f]{40}\$ && '$ALPHA_TREE1' =~ ^[0-9a-f]{40}\$ ]]"
check "operations.json has the deploy" bash -c "python3 -I -c 'import json; o=json.load(open(\"$ROOT/operations.json\"))[\"operations\"]; assert [x[\"kind\"] for x in o]==[\"build\",\"cutover\"] and all(x[\"state\"]==\"ok\" for x in o)'"
eq "operations.json mode 600" "$(stat -c %a "$ROOT/operations.json")" 600

echo "== sourceTree ignores unrelated commits"
commit_change MUD.Web web; commit_change MUD.Modules.Alpha alpha
# shellcheck disable=SC1091
. "$SCRIPTS/lib/source-tree.sh"
eq "core tree unchanged by web and module commits" "$(source_tree "$REPO" HEAD core)" "$CORE_TREE1"
eq "beta tree unchanged by alpha commit" "$(source_tree "$REPO" HEAD module:MUD.Modules.Beta)" "$BETA_TREE1"
check "alpha tree changed" test "$(source_tree "$REPO" HEAD module:MUD.Modules.Alpha)" != "$ALPHA_TREE1"
check "web tree changed" test "$(source_tree "$REPO" HEAD web)" != "$WEB_TREE1"
commit_change MUD.Contracts contracts
check "a contracts change changes every module tree" test "$(source_tree "$REPO" HEAD module:MUD.Modules.Beta)" != "$BETA_TREE1"

echo "== component deploy: module (reuse, hard links, no restart)"
: > "$FAKE_STATE/systemctl.log"; : > "$FAKE_STATE/publish.log"
PREV="$(curname)"; sleep 1.1
"$DEPLOY" hermes --component module:alpha >"$T/out" 2>&1; eq "module deploy succeeds" "$?" 0
NEW="$(curname)"; check "a new release was made and switched to" test "$NEW" != "$PREV"
eq "only the alpha project was published" "$(awk '{print $1}' "$FAKE_STATE/publish.log" | tr '\n' ' ')" "MUD.Modules.Alpha.csproj "
eq "no unit restarted for a module" "$(restarts)" ""
M2="$ROOT/current/manifest.json"
eq "alpha entry updated" "$(jget "$M2" modules.alpha.commit)" "$(head_sha)"
eq "beta entry unchanged" "$(jget "$M2" modules.beta.commit)" "$(jget "$ROOT/releases/$PREV/manifest.json" modules.beta.commit)"
eq "core entry unchanged" "$(jget "$M2" components.core.commit)" "$(jget "$ROOT/releases/$PREV/manifest.json" components.core.commit)"
eq "manifest records what was built" "$(jget "$M2" built)" module:alpha
eq "manifest records the base release" "$(jget "$M2" basedOn)" "$PREV"
check "beta is hard-linked to the old release" test "$(stat -c %i "$ROOT/releases/$PREV/modules/beta/beta")" = "$(stat -c %i "$ROOT/releases/$NEW/modules/beta/beta")"
check "core is hard-linked to the old release" test "$(stat -c %i "$ROOT/releases/$PREV/MUD.Main.dll")" = "$(stat -c %i "$ROOT/releases/$NEW/MUD.Main.dll")"
check "alpha was rebuilt (not linked)" test "$(stat -c %i "$ROOT/releases/$PREV/modules/alpha/alpha")" != "$(stat -c %i "$ROOT/releases/$NEW/modules/alpha/alpha")"
check "the old release's manifest was not rewritten through the link" bash -c "[ \"\$(python3 -I -c 'import json,sys; print(json.load(open(sys.argv[1]))[\"built\"])' '$ROOT/releases/$PREV/manifest.json')\" = all ]"
check "the old release's RELEASE was not rewritten through the link" bash -c "! grep -q '$(head_sha | cut -c1-10)' '$ROOT/releases/$PREV/RELEASE'"

echo "== component deploy: several modules in ONE pass (modules:a,b), one release, no restart"
: > "$FAKE_STATE/systemctl.log"; : > "$FAKE_STATE/publish.log"
PREV="$(curname)"; sleep 1.1
"$DEPLOY" hermes --component modules:alpha,beta --build-only >"$T/out" 2>&1; eq "multi-module build-only succeeds" "$?" 0
MBUILT="$(grep '^BUILT_RELEASE ' "$T/out" | awk '{print $2}')"
eq "current untouched by build-only" "$(curname)" "$PREV"
eq "both module projects were published, nothing else" "$(awk '{print $1}' "$FAKE_STATE/publish.log" | sort | tr '\n' ' ')" "MUD.Modules.Alpha.csproj MUD.Modules.Beta.csproj "
eq "ONE release folder was made" "$(ls "$ROOT/releases" | grep -c "$MBUILT")" 1
eq "manifest records the list as built" "$(jget "$ROOT/releases/$MBUILT/manifest.json" built)" "modules:alpha,beta"
eq "alpha entry is the head" "$(jget "$ROOT/releases/$MBUILT/manifest.json" modules.alpha.commit)" "$(head_sha)"
eq "beta entry is the head" "$(jget "$ROOT/releases/$MBUILT/manifest.json" modules.beta.commit)" "$(head_sha)"
"$DEPLOY" --cutover "$MBUILT" >"$T/out" 2>&1; eq "cutover of the multi-module release succeeds" "$?" 0
eq "ONE switch" "$(curname)" "$MBUILT"
eq "a multi-module build restarts no unit" "$(restarts)" ""
for bad in "modules:" "modules:a," "modules:A,b" "modules:a;ls,b" "modules:a,b,\$(id)" "modules:a b"; do
    eval "\"$DEPLOY\" hermes --component '$bad' --build-only" >"$T/out" 2>&1; eq "refused: $bad" "$?" 1
done
"$DEPLOY" hermes --component modules:alpha,nosuch --build-only >"$T/out" 2>&1; eq "a list with a module that is not in the repo fails" "$?" 1
check "no partial release was left" bash -c "! ls '$ROOT/releases' | grep -q partial"
sleep 1.1; echo beta > "$FAKE_STATE/bad-module"
"$DEPLOY" hermes --component modules:alpha,beta --build-only >"$T/out" 2>&1; eq "one module that does not describe fails the whole pass" "$?" 1
check "and no release was made for it" bash -c "! ls '$ROOT/releases' | grep -q partial"
rm -f "$FAKE_STATE/bad-module"

echo "== component deploy: web restarts only web; core restarts core and telnet"
: > "$FAKE_STATE/systemctl.log"; : > "$FAKE_STATE/publish.log"; sleep 1.1
"$DEPLOY" hermes --component web >"$T/out" 2>&1; eq "web deploy succeeds" "$?" 0
eq "web restarts only the web unit" "$(restarts)" "planar-realms-web "
eq "only the web project was published" "$(awk '{print $1}' "$FAKE_STATE/publish.log" | tr '\n' ' ')" "MUD.Web.csproj "
eq "web entry updated" "$(jget "$ROOT/current/manifest.json" components.web.commit)" "$(head_sha)"
eq "alpha entry kept from the module deploy" "$(jget "$ROOT/current/manifest.json" modules.alpha.commit)" "$(head_sha)"
: > "$FAKE_STATE/systemctl.log"; : > "$FAKE_STATE/publish.log"; sleep 1.1
"$DEPLOY" hermes --component core >"$T/out" 2>&1; eq "core deploy succeeds" "$?" 0
eq "core restarts the game and telnet, not web" "$(restarts)" "planar-realms planar-realms-telnet "
eq "only core projects were published" "$(awk '{print $1}' "$FAKE_STATE/publish.log" | sort | tr '\n' ' ')" "MUD.Main.csproj MUD.PlanarRealms.csproj "
check "web and modules survived the core deploy" bash -c "test -f '$ROOT/current/web/MUD.Web.dll' && test -x '$ROOT/current/modules/beta/beta' && test -f '$ROOT/current/telnet/MUD.Telnet.Host.dll'"
eq "core entry updated" "$(jget "$ROOT/current/manifest.json" components.core.commit)" "$(head_sha)"

echo "== build-only then cutover"
commit_change MUD.Core core
: > "$FAKE_STATE/systemctl.log"; PREV="$(curname)"; sleep 1.1
"$DEPLOY" hermes --component core --build-only >"$T/out" 2>&1; eq "build-only succeeds" "$?" 0
BUILT="$(sed -n 's/^BUILT_RELEASE //p' "$T/out")"
check "it printed the release id" bash -c "[[ '$BUILT' =~ ^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}\$ ]]"
eq "current did not move" "$(curname)" "$PREV"
eq "nothing restarted" "$(restarts)" ""
check "the built release exists with its manifest" test -f "$ROOT/releases/$BUILT/manifest.json"
"$DEPLOY" --cutover "$BUILT" >"$T/out" 2>&1; eq "cutover succeeds" "$?" 0
eq "current moved" "$(curname)" "$BUILT"
eq "cutover restarted what core needs" "$(restarts)" "planar-realms planar-realms-telnet "
"$DEPLOY" --cutover "$BUILT" >"$T/out" 2>&1; eq "cutover of the current release is refused" "$?" 1
"$DEPLOY" --cutover 20990101-000000-aaaaaaaaaa >"$T/out" 2>&1; eq "cutover of an unknown release is refused" "$?" 1
"$DEPLOY" --cutover '../etc' >"$T/out" 2>&1; eq "cutover with a path is refused" "$?" 1
check "nothing was written for the bad id" bash -c "! grep -q '\.\./etc' '$ROOT/operations.json'"

echo "== cutover refused when current moved since the build"
sleep 1.1; commit_change MUD.Core core
"$DEPLOY" hermes --component core --build-only >"$T/out" 2>&1; eq "second build-only succeeds" "$?" 0
STALE="$(sed -n 's/^BUILT_RELEASE //p' "$T/out")"
sleep 1.1; commit_change MUD.Web web
"$DEPLOY" hermes --component web >"$T/out" 2>&1; eq "a deploy moves current meanwhile" "$?" 0
AFTER="$(curname)"; : > "$FAKE_STATE/systemctl.log"
"$DEPLOY" --cutover "$STALE" >"$T/out" 2>&1; eq "stale cutover refused" "$?" 1
check "fixed message" grep -q "release was built on an older release; build again" "$T/out"
eq "current unchanged by refused cutover" "$(curname)" "$AFTER"
eq "nothing restarted by refused cutover" "$(restarts)" ""
check "refusal recorded as failed cutover" bash -c "python3 -I -c 'import json; o=json.load(open(\"$ROOT/operations.json\"))[\"operations\"][-1]; assert o[\"kind\"]==\"cutover\" and o[\"state\"]==\"failed\"'"

echo "== argument checks"
for bad in "--component" "--component x" "--component module:A" "--component module:a/b" "--component 'core;ls'" "--bogus" "--build-only --rollback"; do
    eval "\"$DEPLOY\" hermes $bad" >"$T/out" 2>&1; eq "refused: $bad" "$?" 1
done
eq "release count unchanged by the refusals" "$(rel_count)" "$(ls "$ROOT/releases" | wc -l)"
"$DEPLOY" hermes --component module:nosuch >"$T/out" 2>&1; eq "a module that is not in the repo fails" "$?" 1
check "no partial release was left" bash -c "! ls '$ROOT/releases' | grep -q partial"
check "no build directory left behind" bash -c "! ls '$ROOT' | grep -q '^build\.'"
check "the failure was recorded" bash -c "python3 -I -c 'import json; o=json.load(open(\"$ROOT/operations.json\"))[\"operations\"]; assert o[-1][\"state\"]==\"failed\"'"

echo "== failures behave as before"
PREV="$(curname)"; sleep 1.1; echo beta > "$FAKE_STATE/bad-module"
"$DEPLOY" hermes --component module:beta >"$T/out" 2>&1; eq "a module that does not describe fails" "$?" 1
check "message names the module" grep -q "module 'beta' --describe did not print valid JSON" "$T/out"
eq "current unchanged" "$(curname)" "$PREV"
rm -f "$FAKE_STATE/bad-module"
sleep 1.1; : > "$FAKE_STATE/systemctl.log"; echo planar-realms-telnet > "$FAKE_STATE/restart-fails"
"$DEPLOY" hermes --component core >"$T/out" 2>&1; eq "core deploy with a failing telnet restart exits 1" "$?" 1
eq "previous release restored" "$(curname)" "$PREV"
rm -f "$FAKE_STATE/restart-fails"
echo "a deploy while the lock is held exits 75"
( exec 9>"$ROOT/deploy.lock"; flock -n 9 && sleep 3 ) & HOLD=$!; sleep 0.5
"$DEPLOY" hermes --component web >"$T/out" 2>&1; eq "75 while locked" "$?" 75
"$DEPLOY" --cutover "$BUILT" >"$T/out" 2>&1; eq "cutover is locked out too" "$?" 75
wait "$HOLD"

echo "== prune protects releases the world still runs"
newroot prune
export MUD_KEEP_RELEASES=2
for i in 1 2 3 4 5; do mkdir -p "$ROOT/releases/2026010$i-000000-aaaaaaaaa$i"; : > "$ROOT/releases/2026010$i-000000-aaaaaaaaa$i/MUD.Main.dll"; done
ln -sfn "$ROOT/releases/20260105-000000-aaaaaaaaa5" "$ROOT/current"
mkdir -p "$ROOT/running/modules"
echo '{"release":"20260101-000000-aaaaaaaaa1"}' > "$ROOT/running/core.json"
echo '{"release":"20260102-000000-aaaaaaaaa2"}' > "$ROOT/running/modules/alpha.json"
sleep 1.1
"$DEPLOY" hermes >"$T/out" 2>&1; eq "deploy with old releases succeeds" "$?" 0
check "release named by running/core.json survives" test -d "$ROOT/releases/20260101-000000-aaaaaaaaa1"
check "release named by running/modules/alpha.json survives" test -d "$ROOT/releases/20260102-000000-aaaaaaaaa2"
check "an unreferenced old release is pruned" test ! -d "$ROOT/releases/20260103-000000-aaaaaaaaa3"
check "the previous release is kept" test -d "$ROOT/releases/20260105-000000-aaaaaaaaa5"
echo '{"release":"../../etc"}' > "$ROOT/running/web.json"; echo 'not json' > "$ROOT/running/telnet.json"
sleep 1.1; "$DEPLOY" hermes >"$T/out" 2>&1; eq "bad running records do not break or widen the prune" "$?" 0
check "still protected after a second deploy" test -d "$ROOT/releases/20260101-000000-aaaaaaaaa1"
unset MUD_KEEP_RELEASES

echo "== legacy base release (made by the old script, no manifest)"
newroot legacy
mkdir -p "$ROOT/releases/20260101-000000-aaaaaaaaaa/web" "$ROOT/releases/20260101-000000-aaaaaaaaaa/telnet"
: > "$ROOT/releases/20260101-000000-aaaaaaaaaa/MUD.Main.dll"; : > "$ROOT/releases/20260101-000000-aaaaaaaaaa/MUD.PlanarRealms.dll"
: > "$ROOT/releases/20260101-000000-aaaaaaaaaa/web/MUD.Web.dll"; : > "$ROOT/releases/20260101-000000-aaaaaaaaaa/telnet/MUD.Telnet.Host.dll"
echo "hermes aaaaaaaaaa" > "$ROOT/releases/20260101-000000-aaaaaaaaaa/RELEASE"
ln -sfn "$ROOT/releases/20260101-000000-aaaaaaaaaa" "$ROOT/current"
"$DEPLOY" hermes --component module:alpha >"$T/out" 2>&1; eq "module deploy onto a release with no modules folder succeeds" "$?" 0
eq "legacy core entry is described from RELEASE and marked legacy" "$(jget "$ROOT/current/manifest.json" components.core.legacy)" True
check "alpha exists" test -x "$ROOT/current/modules/alpha/alpha"
check "legacy web entry present" bash -c "grep -q '\"web\"' '$ROOT/current/manifest.json'"

echo
echo "deploy-components-test: $PASSES passed, $FAILS failed"
[ "$FAILS" -eq 0 ]
