# Planar Realms — Local Deployment

Runs `MUD.Main` as a systemd **user** service against the local MongoDB
(localhost, authentication on). Configuration is described in
[CONFIGURATION.md](CONFIGURATION.md).

## Layout

```
~/.config/mud/mongo.env            MUD_MONGO_URI=...   (required, mode 600, not in git)
~/.config/mud/telnet.env           MUD_TELNET_BIND_ADDRESS / MUD_TELNET_PORT overrides for the telnet unit (optional)
~/.config/mud/web.env              MUD_WEB_URL override for the website (optional)
~/.config/systemd/user/planar-realms.service
~/.config/systemd/user/planar-realms-web.service
~/.config/systemd/user/planar-realms-telnet.service
~/.local/share/mud/releases/<UTC timestamp>-<sha>/   one directory per deploy
~/.local/share/mud/releases/<id>/web/                the MUD.Web publish output
~/.local/share/mud/current  ->  releases/<id>        what the service runs
```

## One-time setup (maintainer)

1. Create `~/.config/mud/mongo.env` with the install script. It must
   contain `MUD_MONGO_URI=...` and be readable only by you (`chmod 600`).
2. Install the unit and enable lingering so the service survives logout
   and starts at boot:

   ```bash
   mkdir -p ~/.config/systemd/user
   cp planar-realms.service ~/.config/systemd/user/
   systemctl --user daemon-reload
   loginctl enable-linger "$USER"
   ```
3. Run the first deploy (below), then `systemctl --user enable planar-realms`.

Core has no telnet port since card P7-3: players connect through the telnet unit below, which is therefore required for
playing over telnet. The unit restarts on failure after
5 s and gives up after 5 failed starts in 2 minutes (for example when
`MUD_MONGO_URI` is missing), so a bad config does not loop forever.

**Modules and the start limit (P4-3, D70).** Core now scans a modules directory and starts every module it finds as a child
process (see "Modules" below). The game unit allows at most 3 restarts within 5 minutes
(`StartLimitBurst=3`, `StartLimitIntervalSec=300`) and then stays failed. This is what ends the loop when a module marked
required never becomes Ready: core exits with a clear error after the start-up timeout, systemd restarts it, and after the third
try systemd stops. Reset it with `systemctl --user reset-failed planar-realms`, fix the module, then start the unit.
The unit also sets `KillMode=control-group` and `TimeoutStopSec=60` so stopping core also stops its module children, and
`Environment=DOTNET_ROOT=/usr/share/dotnet` (change it if dotnet lives elsewhere on the host; the supervisor passes it to modules).
**This changes the earlier "5 starts in 2 minutes" limit of the game unit; copy the unit again and run `systemctl --user daemon-reload`.
The web unit keeps its own limit.**

## Modules (phase 4)

Modules are separate programs that core starts and supervises. They need no unit of their own.

- **Directory.** `ModuleHost:ModulesDirectory` in `appsettings.json` (default `modules` next to `MUD.Main`; a relative path is
  relative to the release). One folder per module, the executable inside named after the folder: `modules/desert/desert`.
  `scripts/deploy.sh` publishes every module into `<release>/modules/<name>/` (framework-dependent). A module is every
  `MUD.Modules.*` project except `MUD.Modules.Sdk` whose OutputType is Exe; the folder and the executable are the project's
  AssemblyName, so a new module needs no script edit. Before `current` is switched the script runs each `<exe> --describe`
  with the host's dotnet (`DOTNET_ROOT`, or the directory of the `dotnet` found on PATH) and requires valid JSON that names the
  module; a build failure, a missing executable or a module that does not describe fails the deploy and leaves `current` alone. The
  output lists what was published (`Published modules (3): desert hello temple`).
- **Which modules start.** `ModuleHost:EnabledModules` (comma separated; default `desert,temple`) names the modules core starts
  by itself. Every published module is still scanned and described, so its behaviors show in the catalogue (Behaviors page);
  one that is not listed (`hello`, the SDK sample) stays Stopped until an admin runs `modules start hello`. Blank or missing
  starts every module found (the earlier behaviour). MODULES.md had no such setting (every launch entry always runs).
- **Grants.** Modules get capabilities only from `~/.config/mud/module-grants.yaml` (see MODULE_DESERT.md and MODULE_TEMPLE.md
  for the lists). With no file or no entry a module starts, logs why and does nothing. The deploy does not create this file.
- **A module that fails to start does not stop the game.** Only a module whose `--describe` says `required: true` holds the
  front-end gate and can make core exit. desert, temple and hello are not required, so a crash, a hang or a refused start is
  logged and retried with backoff (then Failed) while the game starts normally (tests: ANonRequiredModuleThatNeverConnectsDoesNotHoldTheGate,
  ANonRequiredModuleThatFailsToStartDoesNotStopTheGateOpening).
- **`--describe`.** Every module executable prints one JSON document for `--describe` and exits without connecting:
  `{"name","version","contract_version","arguments","behavior_types","required"}`. Core refuses a contract version that differs
  from its own at scan time. The `required` flag comes from this output.
- **Start-up.** Core starts the modules after the world is loaded and holds `frontends.sock` shut to front ends (a Connect is refused; the telnet host retries by itself) until every required module
  reports Ready. If one is not Ready within `ModuleHost:StartupTimeoutSeconds` (30), core stops the modules it started, prints
  `STARTUP FAILED: Required module ...` to standard error (the journal) and exits with status 1.
- **Restarts.** A module that ends unexpectedly is restarted after `RestartBackoffSeconds` (1, 2, 5, 10, 30 seconds, the last repeats).
  `CrashLoopMaxCrashes` (5) crashes within `CrashLoopWindowSeconds` (300) mark it failed; an admin `modules start <name>` clears that.
  A module that stops answering Ping for `PingTimeoutSeconds` (30) is stopped and restarted like a crash.
- **Stale processes.** Before every start, core ends other processes of the same user whose executable is that module's full path
  (terminate signal, `TerminateGraceSeconds` (5) of grace, then kill). A module started by hand from the same path is therefore
  killed the next time core starts that module. Two cores sharing one modules directory are not supported.
- **Logs.** Each module's standard output and error appear in core's log with a `[module:name]` prefix: `journalctl --user -u planar-realms -f | grep '\[module:'`.
- **Admin command** (Admin role only): `modules list`, `modules rescan`, `modules start|stop|restart <name>`, `modules grants reload`.
  There is no development token and no `modules token` or `modules reload` (D69, D67).
- **Not verified:** none of this has run against a real module under systemd on a host; the tests use shell-script modules.

## Website unit (maintainer, optional)

`planar-realms-web.service` runs `MUD.Web` (see [WEB.md](WEB.md)) from `current/web/MUD.Web`. It
reads only the optional `~/.config/mud/web.env` (it no longer reads `mongo.env`: the web has no database access and talks to core on
`frontends.sock`).
It listens on `http://127.0.0.1:5080` by default (set in the unit); to change that, put
`MUD_WEB_URL=...` in `web.env`. Restart policy and start limits are the same as the game unit
(restart on failure after 5 s, give up after 5 failed starts in 2 minutes). It does not start the
game World or telnet server. The unit has no `Requires=` on the game unit, but its pages need core running: with core down
they show a fixed "not reachable" message and sign-in does not work.

The site speaks plain HTTP and the login sends the password in clear, so keep the default
localhost bind unless something in front of it provides HTTPS (see WEB.md).

### Behind `tailscale serve`

The live site is `https://persephone.tail901d99.ts.net` (443, tailnet only) proxied to `http://127.0.0.1:5080`; `tailscale serve`
only listens on 443 and 8443. It terminates TLS and forwards the original `Host` plus `X-Forwarded-For`, `X-Forwarded-Proto` and
`X-Forwarded-Host`; Kestrel only sees plain http from 127.0.0.1.

- **Forwarded headers.** `MUD.Web` applies `X-Forwarded-For/Proto/Host` (`UseForwardedHeaders`, `ProxyHeaders.Configure`) only when the peer is
  loopback (`KnownProxies` = 127.0.0.1 and ::1, `KnownNetworks` empty, `ForwardLimit` 1). From any other peer they are ignored. Behind the proxy
  `Request.IsHttps` is therefore true and `mud.session` is `Secure`; on plain `http://127.0.0.1:5080` (no forwarded headers) it is not, so local use works.
- **Post-login "Unable to connect" (root cause).** The login redirect was an absolute `Location: http://persephone.tail901d99.ts.net/character`
  (scheme from Kestrel's plain-http view, host from the forwarded `Host`). The phone followed it to port 80, where nothing listens; reload worked
  because the browser then upgraded to https. Reproduced with a local proxy that mimics `tailscale serve` in front of a throwaway core (scripts/e2e
  setup): `POST /login -> 302 Location: http://persephone.tail901d99.ts.net/character`. Now every redirect leaves as a path (`/character`, `/login`),
  which the browser resolves against the https origin it used. Nothing on the phone needs changing (the `phone.` in the screenshot was most
  likely the clipped left of `persephone`).
- Not changed here: the antiforgery cookie is still not `Secure` behind the proxy (separate concern).

Install after the first deploy has produced `current/web` (nothing here is done by `deploy.sh`):

```bash
cp planar-realms-web.service ~/.config/systemd/user/
systemctl --user daemon-reload
systemctl --user enable --now planar-realms-web
```

Check with `systemctl --user status planar-realms-web` and `curl -sI http://127.0.0.1:5080/login`.

## Telnet host unit (maintainer; cards P7-2 and P7-3)

`planar-realms-telnet.service` runs `MUD.Telnet.Host`, the telnet front end as its own process, from `current/telnet/MUD.Telnet.Host`.
It has no database access: it talks to core on `frontends.sock` through the Session service (see [SESSION_API.md](SESSION_API.md)).
Since card P7-3 this is the only telnet listener: the in-process telnet server was removed from `MUD.Main`, and `MUD_BIND_ADDRESS`,
`MUD_PORT`, the `--ip`/`--port` options and `TelnetSettings` in `appsettings.json` no longer exist. Enable this unit to play over telnet.

Settings (environment variables; the unit sets the first two, `~/.config/mud/telnet.env` may override any of them):

| Variable | Default | Meaning |
|---|---|---|
| `MUD_TELNET_BIND_ADDRESS` | `0.0.0.0` | Address to listen on. |
| `MUD_TELNET_PORT` | `7680` | Telnet port. |
| `MUD_RUN_DIRECTORY` | `$XDG_RUNTIME_DIR/mud`, else `~/.local/share/mud/run` | Where core's `frontends.sock` is (same rule as core). |
| `MUD_FRONTEND_TOKEN_FILE` | `~/.config/mud/frontend-token` | The mode-600 token file core creates (D66). Read at every connect attempt. |
| the telnet limits | see `TelnetLimits` | `MUD_MAX_LINE_LENGTH`, `MUD_MAX_CONNECTIONS`, `MUD_IDLE_TIMEOUT_*` and the others of the in-process server. |

**Core restarts (D29).** When core stops or restarts, every open telnet session is told "The world is restarting. Please reconnect in a
moment." and closed. A player who connects while core is away gets the same message. The host reconnects to core by itself, waiting 1, 2,
5, 10, 30 seconds between attempts (the last repeats; starts over after a success). The host does not need a restart when core does.
These wait times are an implementer choice, not an owner decision. The unit starts after `planar-realms.service` but does not require it.

Install after the first deploy has produced `current/telnet` (`deploy.sh` does not install units):

```bash
cp planar-realms-telnet.service ~/.config/systemd/user/
systemctl --user daemon-reload
systemctl --user enable --now planar-realms-telnet
```

`deploy.sh` publishes the host into `telnet/` of every release and restarts the unit only if it is enabled. Check with
`systemctl --user status planar-realms-telnet` and `journalctl --user -u planar-realms-telnet -f`.

Not verified: the unit has not been started under systemd, and no live telnet session was played through the host against a running core
(no MongoDB in the sandbox). The reconnect logic and the Session service round trip are covered by `MUD.Tests/TelnetHostTests.cs`.

## Deploying

```bash
scripts/deploy.sh [ref]      # ref defaults to hermes; everything, as described here
# One component, or build and cutover separately: see "Deploy records and component deploys"
```

The script:

1. Fetches `ref` (branch, tag or sha) from the repo's `origin` into a fresh
   temporary build directory, so no local working-tree state leaks in.
   The remote can be overridden with `MUD_REPO_URL`.
2. Runs `dotnet publish` (Release) for `MUD.Main` and `MUD.PlanarRealms`
   into one new release directory. The `MUD.PlanarRealms.dll` has to sit next
   to `MUD.Main` for the content scan. `MUD.Web` is published into the `web/`
   subdirectory of the same release so its files do not mix with the game's.
3. Atomically repoints the `current` symlink and runs
   `systemctl --user restart planar-realms`, then restarts
   `planar-realms-web` only if that unit is enabled (otherwise it prints a
   note and skips it, so deploying before the web unit is installed works).
   If either restart fails, it points `current` back at the previous release
   and restarts again.
4. Keeps the newest 5 releases (`MUD_KEEP_RELEASES`, minimum 2), never
   removing the current or previous one.
5. Prints how to roll back.

Other overrides: `MUD_DEPLOY_ROOT` (default `~/.local/share/mud`),
`MUD_SERVICE` (default `planar-realms`) and `MUD_WEB_SERVICE` (default
`planar-realms-web`). Requires `git` and the .NET 8 SDK
on the host. The script never touches `mongo.env` (only the game unit reads it).

Note: a deploy restarts the game, which disconnects connected players.
Runtime state is written through to MongoDB (see RUNTIME_STATE.md).

## Where the deployment code lives

All of it is in `MUD.Core/Deployment/`, namespace `MUD.Core.Deployment`: the admin api parts `AdminApi.Update.cs`, `AdminApi.ModuleUpdate.cs`, `AdminApi.Deployment.cs`; the update run\n(`UpdateManager`, `UpdateRun`, `UpdateReport`, `UpdateSettings`, `UpdateTarget`, `StartUpdateResult`, `AbortResult`, the host seam `IUpdateRunner` / `SystemUpdateRunner`, `UpdateBranchStore`,\n`CountdownAnnouncer`, `ModuleUpdateDriver`); the records (`DeployRecords.cs`, `OperationsWriter`); status and inspection (`DeploymentStatusService`, `RepoInspector`, `ModuleDeployment`).\n
## Deploy records and component deploys (deploy series, card A)

The world keeps three kinds of record so "what is running, what is deployed and what is the branch" can be compared (the website pages that use
them are later cards of the series). All of them live in the deploy root (`~/.local/share/mud`, or `MUD_DEPLOY_ROOT`); files are mode 600.

| Record | Written by | What it says |
|---|---|---|
| `releases/<id>/manifest.json` | `deploy.sh` | what that release was built from |
| `releases/<id>/RELEASE` | `deploy.sh` (kept) | `<ref> <sha10>`, unchanged format |
| `running/core.json`, `running/web.json`, `running/telnet.json` | each executable at start | what is RUNNING (not inferred from the symlink) |
| `running/modules/<name>.json` | core, when the module reaches Ready | the release folder the module was started from, and its commit |
| `operations.json` | scripts (`scripts/lib/ops.sh`); core reads it, and writes the `handover` entries of a module hand-over itself (`OperationsWriter`, same lock file, same schema) | the last 20 deploy operations |
| `repo-cache.git/` | core's repository inspector | a bare clone of the configured branch (never a checkout) |

**Manifest** (schema 1): `{"schema":1, "branch", "builtAt", "release", "basedOn", "built", "components":{"core":{commit, sourceTree}, "web":..., "telnet":...}, "modules":{"<name>":{commit, sourceTree}}}`.
`commit` is the full sha the component was built from. `sourceTree` is the git tree sha of the component's source folders at that commit, so a
commit that touches nothing the component is built from does not change it: core = every top-level entry except `MUD.Web*`, `MUD.Telnet*` and
`MUD.Modules.*`; web = `MUD.Web`, `MUD.Contracts`, `MUD.Data`; telnet = `MUD.Telnet`, `MUD.Telnet.Host`, `MUD.CoreApi`, `MUD.CoreApi.Client`, `MUD.Contracts`;
module = `MUD.Modules.<X>`, `MUD.Modules.Sdk`, `MUD.Contracts`. (The web and telnet lists are the project references of those projects; if a project
gains a reference to another folder, add it in both implementations below.) Built with plumbing only (`ls-tree` of the commit's top level, a filter, `mktree`) by
`scripts/lib/source-tree.sh`; core computes the same rule in `MUD.Core/Deployment/RepoInspector.cs` (`SourceTreeRules`), and a test runs both on one repository and
compares. `built` is what that deploy rebuilt (`all`, `core`, `web`, `module:<name>`); `basedOn` is the release it carried the rest over from. A release made by the
old script has no manifest: readers describe it from `RELEASE` and its folders (`legacy: true`, commit = the short sha, no `sourceTree`), and the first component
deploy on top of it writes a manifest that carries those legacy entries over unchanged.

**Build stamp.** `deploy.sh` passes `-p:InformationalVersion=<branch>+<full commit>` (and `IncludeSourceRevisionInInformationalVersion=false`) to every `dotnet publish`,
so each executable carries it. `MUD.Contracts/BuildStamp.cs` is the one helper (MUD.Core, MUD.Web, MUD.Telnet.Host and `MUD.Modules.Sdk` all reference MUD.Contracts):
`BuildStamp.Current` / `BuildStamp.Of(assembly)`. A plain developer build has no stamp (empty branch and commit). A module also reports it in `--describe` as
`"build":{"branch","commit"}` (additive; core ignores it when absent).

**Running records** (`MUD.Contracts/RunningRecord.cs`): `{component, branch, commit, release, pid, startedAt}`. Core writes `running/core.json` when it has opened
for players, web on `ApplicationStarted`, telnet after it connects to core. `release` is the folder name under `releases/` the process's own files sit in
(`AppContext.BaseDirectory`), so it is real even when `current` has moved since. Core writes `running/modules/<name>.json` from the supervisor's `ModuleBecameReady`
hook (commit from the module's own describe stamp, else from the manifest of the release folder it was started from). Writing never stops a process from starting.
A record whose `pid` no longer exists is a leftover: readers report it `alive: false` and ignore it when deciding that a restart is needed.

**Operations record** (`operations.json`): `{"schema":1,"operations":[{id, component, kind, phase, state, startedAt, finishedAt, fromCommit, toCommit, message, logPath}]}`, oldest
first, the last 20 kept. `kind`: check|build|countdown|cutover|handover|health. `state`: running|ok|failed|up_to_date|cancelled. One writer API, `scripts/lib/ops.sh`
(`ops_init`, `ops_begin`, `ops_update`): read-modify-write under an `flock` on `operations.json.lock`, atomic rename, mode 600; a recording error never fails a deploy. Core
reads it (`OperationsRecord`) and drops entries outside the vocabulary. `deploy.sh` records a `build` and a `cutover` operation. `update-status.json` is a different record and stays: it holds the ONE current or last website-triggered update run (`UpdateRun`: ref, unit, problems, result message, countdown end, exit code), which
`operations.json` (one log entry per phase) does not carry. The Update page, the abort and the countdown read it; a running update is shown from it exactly as before.

**Component deploys.**

```bash
scripts/deploy.sh <ref> --component core|web|module:<name>   # build one component, switch, restart what it needs
scripts/deploy.sh <ref> [--component C] --build-only          # build and verify into a new release folder; no switch, no restart
scripts/deploy.sh --cutover <release id>                      # switch to a built release and restart what its build needs
```

`--component all` (the default) is today's behaviour: everything is built from a clean fetch and all three units restart. A component deploy fetches `<ref>`
afresh, makes a NEW release folder by `cp -al` (hard links) of the folder `current` points at, replaces only that component's files in it (core: everything at the
root except `web/`, `telnet/`, `modules/`; web: `web/`; module: `modules/<name>/`), re-creates `RELEASE` and `manifest.json` (they are hard links into the old release, so they are
removed first and never written through) and writes the manifest with the new component's entry and every other entry unchanged. Then it switches `current` and restarts:

| Component | Restarts |
|---|---|
| core | `planar-realms` and `planar-realms-telnet` |
| web | `planar-realms-web` only |
| `module:<name>` | nothing (the hand-over of a running module is card C) |

Same as a full deploy: the deploy lock (exit 75), the `--describe` check for a module (a module that does not describe fails the deploy before `current` moves), `.partial`
cleanup, and a restart failure puts the previous release back and exits 1. `--component module:<name>` for a name that is not in the branch fails. Arguments are checked against
a fixed vocabulary (`all|core|web|module:[a-z0-9_]+`, a release id `^[0-9]{8}-[0-9]{6}-[0-9a-f]{10}$`); nothing else reaches a path or a command. `--build-only` prints
`BUILT_RELEASE <id>`; `--cutover <id>` refuses an unknown release, one that is already current, or one that is not a complete release, and restarts according to the `built` value in that
release's manifest. A release that was built but never switched to is an ordinary release folder; the prune treats it like any other.

*Why telnet follows core.* The telnet host holds only connections; it reaches core through `frontends.sock`. When core restarts, `ReconnectingCoreApi` ends the open sessions with
"world is restarting" and reconnects with backoff (1, 2, 5, 10, 30 s) by itself, so a core-only restart does not strictly need a telnet restart. The series restarts telnet with core
anyway (as full deploys already do) so that the telnet process always matches the core contract it talks to and starts with a clean front-end registration. What was verified:
the reconnect code and its unit tests (`TelnetHostTests`), not a restart on the live host (see "Not verified").

**Pruning.** After a deploy, releases beyond the newest `MUD_KEEP_RELEASES` (default 5, minimum 2) are removed, except the current and previous releases and **every release
named by a `running/*.json` or `running/modules/*.json` record** (a hard-linked release that a running module was started from must stay: the module's files are on disk there).
A record that is unreadable, not a release id, or names a path is ignored (it can neither protect nor widen the prune). Without `python3` nothing is pruned (and the script says so).
Component deploys need `python3` (for the manifest); `deploy.sh` fails early when it is missing.

**Repository inspection** (core, `IRepoInspector` / `RepoInspector`). Configuration `WorldSettings:Update:Repo` (the fetch source; default: the `origin` of `RepoPath`) and
`WorldSettings:Update:Branch` (default `hermes`); a branch that is not a plain name makes the inspector inert. It keeps `<deploy root>/repo-cache.git` (bare), runs `git fetch`
of the configured branch only (30 s limit; a failure keeps the last good data and sets an error: `The repository could not be fetched.` or `...did not answer within 30 seconds.`; after a
core restart the cache of the earlier run is the last good data), resolves the head, lists the modules that exist AT THE HEAD by reading the tree (every `MUD.Modules.*` folder except
`MUD.Modules.Sdk` whose `.csproj` blob, read with `git cat-file`, has `<OutputType>Exe</OutputType>`; name = `AssemblyName`, else the lower-cased suffix, exactly as `deploy.sh` does),
computes each component's source tree, and answers `ChangesSince(commit)` (commits behind, changed paths and top-level areas, from `rev-list --count` and `diff --name-only`).
All of it is argv-only git plumbing (`SystemGitRunner`, `GIT_TERMINAL_PROMPT=0`, `GIT_ALLOW_PROTOCOL` without `ext`), nothing is checked out, and nothing comes from a request.
The first status request fetches; later ones refresh in the background when the data is older than 60 s and answer from memory meanwhile.

**Derived state** per component (`DeploymentStatusService`): `core`, `web` and `telnet` are compared with the head **by commit** ("same commit", as the owner asked; telnet by source tree because
most commits do not touch it); a module is compared **by source tree**, so an unrelated commit does not make it out of date. `up_to_date`; `out_of_date`; `deployed_not_running`
(a live process's recorded commit differs from the deployed one: the world still runs the older build until it restarts); `not_deployed` (in the repo, not in the manifest of `current`); `orphan`
(deployed or running but not in the repo); `unknown` (the repository has never been reachable). With a stale repository the last good head is still used and the error is reported next to it. The
commits-behind count and changed areas are informational; `touches_own_paths` says whether they include one of the component's own source folders. A legacy entry has no source tree, so a
module made by the old script reads `out_of_date` until it is deployed once with the new script.

## Seed maps survive a deploy

The generator's map files (`MUD.Main/Content/maps/*.map.yaml`) are published into the new release folder on every deploy, so anything written there would be lost. Seed maps
therefore live in the MongoDB collection `seed_map` (specs/TERRAIN_GENERATORS.md "Seed maps"); maps created or edited on the website are kept across deploys, rollbacks and restarts.

- **First start after this change** (and every later start): core inserts each repository map file that has **no** `seed_map` record of that name (`source: file`, version 1, and its
  area when the area has no record) and logs `Seed maps: '<name>' seeded from its file`. It **never overwrites** an existing record: the website's copy wins, so a changed repository map
  file does not reach a database that already holds that map (edit it on the website instead; deleting the record lets the next start seed the file again). Invalid files are skipped and logged
  (`Seed maps: map file '<name>' skipped: ...`).
- The content directory stays the fallback for a map name that has no record, and `genmap` still writes `<content>/<prefix>.yaml` into the release's content folder (as before; that file is
  regenerated on demand and is not the seed map).
- **Rollback.** A rollback to a release from before this change does not read `seed_map`: its commands and regen use the files of that release. Seed maps edited on the website stay in the database
  and are used again by the next release that has this change.
- **Backups.** `seed_map` is ordinary game data: include it in any MongoDB backup with the other collections.

## First start after the default area change

The first start of core after the deploy that introduces the `default` area **re-keys stored data** (`DefaultAreaMigration`, run by
`MUD.Main` right after the world object is built and before the content import, the room load and the start room lookup). It moves the
areas `sample_area` and `sample_land` into `default` by replacing the key prefix `sample_area.` / `sample_land.` with `default.` and
setting `Area` to `default`: rooms, item templates, NPC templates, terrain types, plus every stored reference (exits of all rooms, player
`CurrentLocationId`, copied reward `templateId`, string values in room behavior `config`, the `terrain` / `neighborTerrain` of the terrain
library entries). `appsettings.json` ships `WorldSettings:StartRoomKey` = `default.hall`; a host with its own appsettings must change it
by hand. `planar_centrum` and `sample_city` are not touched. It is idempotent: the second start logs nothing.

Log lines (console, journal of `planar-realms`), one per moved key, then a summary:

```
Default area: record 'default' created.
Default area migration: sample_area.hall -> default.hall
Default area migration: sample_area.red_robe -> default.red_robe
Default area migration: sample_land.grass -> default.grass
Default area migration: terrain_fragments 'grass-ground-1': terrain sample_land.grass -> default.grass
Default area migration: player 6a... : location sample_area.entry -> default.entry
Default area migration: room planar_centrum.x: references rewritten
Default area migration: area record 'sample_area' removed.
Default area migration: 6 room(s) moved, 0 other room(s) with references rewritten, 1 player(s), 1 item template(s), 0 NPC template(s), 4 terrain type(s), 29 entries re-scoped, 2 area record(s) removed, 1 created, 0 collision(s).
```

A collision (the target id already exists, or two sources would share it) is logged as
`Default area migration: ERROR collision (room): sample_area.hall -> default.hall: default.hall already exists; the rooms of that area are not moved.`
and nothing of that kind is moved for that area; independent kinds still move and the old area record is kept ("area record
'sample_area' kept: N document(s) still use it"). Resolve it by hand (move or delete the colliding record) and restart: the next start
finishes the rest. If the start room named by `WorldSettings:StartRoomKey` does not exist after the migration, core logs
`ERROR: the start room '...' (WorldSettings:StartRoomKey) does not exist in the database.` and continues. (Before this change nothing
checked the start room at start: a new character was given the missing key as its location and had no current room, and the
"world shifted" fallback for a deleted room also does nothing when the start room is missing. Only the log line is new; the behaviour is
unchanged.)

Recovery: the log lists every `old -> new` mapping and the migration only replaces a prefix, so it can be reversed by hand or by a
one-off script from the log. Audit rows record nothing for it (the actor is the migration) and are left as they were. Take a database
backup before the first start if the data matters.

## Rolling back

```bash
scripts/deploy.sh --rollback
```

This repoints `current` to the newest release directory that is not the
current one and restarts the game service and, if enabled, the web service.
The release that was rolled back from is kept, so running `--rollback` again
switches forward again. A release made before the website existed has no
`web/` directory; rolling back to it still works for the game, but the web
restart will fail (a warning is printed) until you roll forward. To pick a
specific release:

```bash
ln -sfn ~/.local/share/mud/releases/<id> ~/.local/share/mud/current
systemctl --user restart planar-realms planar-realms-web
```

## One deploy at a time

`scripts/deploy.sh` (and `--rollback`) takes a non-blocking `flock` on `<deploy root>/deploy.lock` before it does anything. When another deploy
holds it, the script prints `deploy: another deploy is running` and exits **75** without touching anything. So the website's Update button, the
`kanban-auto-deploy` cron job and a person can never overlap. The lock is released when the script exits (the `dotnet publish` children do not
inherit it). Anything that runs `deploy.sh` must treat 75 as "not now", not as a failed deploy: `~/.hermes/scripts/kanban_auto_deploy.py` still
sees any non-zero exit as a failed attempt, so it needs a small follow-up by its owner (retry later on 75).

## Updating from the website (Admin > Update)

An admin opens `/admin/update` and presses **Update Core** or **Update Website** (each after a confirmation). Core, not the website, does the work. The website only
asks core (`GetUpdateStatus`, `GetDeploymentStatus`, `StartUpdate`, `AbortUpdate`, `SetUpdateBranch`, specs/ADMIN_API.md "Update"). One operation runs at a time. Nothing in a
request names a path, a command or a ref: `StartUpdate` carries a fixed component (`core` or `web`), the branch is core's effective branch.

**Configuration** (core, `WorldSettings:Update`, see specs/CONFIGURATION.md): `Enabled` (default **false**), `RepoPath` (default `~/Repos/MUD`), `Branch` (the DEFAULT branch,
default `hermes`; `Ref` is the older name for the same thing), `DeployRoot` (default `~/.local/share/mud`), `CountdownSeconds` (default 30, held to 10..300). The shipped
`appsettings.json` has it disabled. To turn it on the owner uses the unit's environment (a release's `appsettings.json` is replaced by every deploy): a drop-in
`~/.config/systemd/user/planar-realms.service.d/update.conf` with `[Service]` and `Environment=MUD_WorldSettings__Update__Enabled=true`, then `systemctl --user daemon-reload`
and a restart of `planar-realms`. Paths must be absolute and made of safe characters, else the feature is "not configured": both rpcs answer REFUSED with "Updating from the
website is not configured on this host." and the page shows that sentence instead of the sections.

### The branch

Which branch Update Core, Update Website and (later) the Modules page compare against and build is the **effective branch**: `<deploy root>/update-settings.json`
(`{branch, changedAt, changedBy}`, written by core through a temp file and a rename, mode 600) when it holds a valid branch, else `WorldSettings:Update:Branch`. It lives in the deploy root
because core must not rewrite its configuration and a release is replaced by every deploy. Core reads it on every use (so it survives a core restart) and tells the repository inspector
when it changes. The page shows the branch and where it comes from ("config default" or "set on the website"). `SetUpdateBranch(branch)` (admin only):

1. pattern `^[A-Za-z0-9._/-]+$`, no leading dash, no `..`, at most 100 characters (else INVALID, before anything else happens);
2. refused while an operation runs (REFUSED "An operation is running..."), also when one starts while the remote is being asked (the same reservation);
3. the branch must EXIST on the remote: `git ls-remote --heads -- <repository> refs/heads/<branch>`, 15 s, argv, no shell (NOT_FOUND, or FAILED "The remote could not be asked...");
4. **audit row first** (entity `deployment`, field `branch`, old -> new), then the file is written, then the inspector switches (its snapshot is emptied: the next read fetches the new branch).

Changing the branch does nothing else: no fetch-and-deploy, no restart, no operations record (the audit row is the record). Core, website and modules then show as out of date until each is updated.
The update wrapper is handed the effective branch by core as its first argument; it never reads `update-settings.json` and no request field reaches it.

### What happens on Start

In this order, on the game thread: role check (admin); refuse when an operation runs or one started in the last 2 minutes; **audit row** (entity `deployment`, field `update`, new value
`<component> at <head sha10> on <branch> by <admin>`; if it cannot be written nothing starts); `update-status.json` written as running (phase check); then the transient unit:

```
systemd-run --user --collect --quiet --unit=planar-realms-update-<yyyymmdd-HHMMSS> --property=RuntimeMaxSec=3600 \
    --setenv=MUD_DEPLOY_ROOT=<deploy root> <RepoPath>/scripts/update-run.sh <branch> <stamp> <core|web> <countdown seconds>
```

An argv, never a shell string. **Why a transient unit:** a deploy restarts `planar-realms` or `planar-realms-web`; a process started by either would die with its unit's cgroup. The
transient unit is its own cgroup under the user manager, so it survives the restarts it causes. No sudo, no Mongo credentials (the wrapper never reads `mongo.env`).

### The flow (`scripts/update-run.sh <branch> <stamp> <component> <countdown>`)

It validates its arguments (exit 64), takes `<deploy root>/update.lock` (flock, non-blocking, exit 75), and runs these phases, each written to `update-status.json` (`phase`, `phaseMessage`)
and to `operations.json` (specs "Deploy records"):

1. **check**: `git ls-remote` of the branch head. Head equals the deployed AND the running commit of the component: state **`up_to_date`** ("Already up to date at <sha10>"), nothing built, nothing restarted.
   Head equals the deployed commit but the running process is older (built earlier, never restarted): the build is skipped and it goes straight to the restart (the log says so).
2. **build**: `deploy.sh <branch> --component <core|web> --build-only` (card A). The game keeps running: no downtime. A failed build changes nothing: state **`failed`**, the build output in the log,
   "Nothing was changed; the game keeps running."
3. **countdown** (core only): status shows phase `countdown`, `countdownEndsAt` and `countdownSeconds`. **Core announces it** (see below); the wrapper only keeps the clock. During it an admin can press
   **Abort restart**: core writes `<deploy root>/update-abort` holding the unit name (mode 600, audited first); the wrapper sees it, removes it and ends with state **`cancelled`**: the new release stays built
   but is not switched (`Restart cancelled. Release <id> is built but not switched; the game keeps running.`). A marker naming another unit is ignored. A last look at the marker is taken before the cutover.
4. **cutover**: `deploy.sh --cutover <release id>` switches `current` and restarts what the build needs (core: `planar-realms` and `planar-realms-telnet`; web: `planar-realms-web` only). The graceful stop of the game is
   the unit's SIGTERM handling, which is `ShutdownCoordinator` (stop accepting, notify clients, save and drain, close; 10 s save timeout). The cutover refuses a component build whose base release is no longer `current`
   (card A). `deploy.sh` restores the previous release when a restart fails; the wrapper never rolls back by itself.
5. **health** (waits `MUD_UPDATE_WAIT`, default 15 s, then retries up to `MUD_UPDATE_HEALTH_TIMEOUT`, default 90 s): core: both units active, the telnet banner, core accepts a connection on `frontends.sock`, and
   `running/core.json` holds the target commit. Web: the unit active, `/login` answers 200 and `running/web.json` holds the target commit. A problem: state **`failed`** with the problems and
   `Roll back with: <RepoPath>/scripts/deploy.sh --rollback`. Nothing is rolled back automatically.

A unit that is stopped or killed leaves state `failed` ("The update was interrupted.") and the open operation entry `failed`, never `running`. The last 10 logs are kept. Files are mode 600.
Called with only `<branch> <stamp>` the wrapper does the older whole-release update (`deploy.sh <branch>`, a fixed wait, the three units, `/login`, the banner) exactly as before; the page does not use it.

`update-status.json`: `{state: running|ok|failed|up_to_date|cancelled, ref, startedAt, finishedAt, fromRelease, toRelease, exitCode, logPath, unit, problems[], component, phase, phaseMessage, targetCommit,
countdownEndsAt, countdownSeconds, resultMessage}`.

### The countdown, announced by core

Core reads the status once a second (`CountdownAnnouncer`, `MUD.Core/Deployment`) and, through `World.BroadcastToPlayers` (a message to every connected player on the game thread, so telnet and every front end get it
as they get any message), says "The game will restart for an update in N seconds." at the start (N = `Update:CountdownSeconds`) and again at 20, 10, 5, 4, 3, 2 and 1 second(s) before the restart (those are for 30 s;
other lengths scale them, always below the length). A step skipped by a slow tick is not said late. An abort says "The restart was cancelled. The game keeps running." Core, the website and the page therefore show the
same countdown from the one status file. The timing is driven by an injected clock in the tests.

### When core restarts

A restart of core ends the web sessions: sessions live in core's memory, so after the restart the old token is refused and the admin signs in again (the page says so: "The game restarted and ended your session. Sign in
again to see the result of the update."). While core is gone the website shows "Restarting... waiting for the game to come back" on the Update page and in the banner (an unreachable core in the middle of an operation is the
restart, not an error) and keeps asking until core answers; a page opened cold while core is down shows the normal "not reachable" message. An Update Website restarts the website itself: the circuit drops, the browser
reconnects (or reloads) and the page resumes from the status file and the operations record.

### Progress everywhere (admins)

A scoped `UpdateStatusService` reads `GetUpdateStatus` (every 3 s while something runs, every 30 s otherwise) and an admin-only banner under the top bar says "Updating core: building..." / "restart in 17 s" /
"health check" with a link to `/admin/update`. Only an admin's circuit starts the service; core refuses everyone else anyway.

**Recovery and reading the log.** `scripts/deploy.sh --rollback` switches back to the previous release (also from the shell if the website is down). The log of every run is
`<deploy root>/update-logs/<stamp>.log` (also `journalctl --user -u planar-realms-update-<stamp>` while the transient unit exists). "Another deploy is running" means `deploy.lock` was held (exit 75): nothing was changed.
The log tail the page shows is the last 60 lines, at most 12000 characters and 300 per line, with control sequences removed and anything token-like, a `mongodb://` URI, `user:password@` or a `name=value` whose name
mentions token, secret, password, api key, authorization, bearer, credential or mongo replaced by `[hidden]` (a 40-character commit sha is kept). Only a plain `*.log` name inside `update-logs/` is ever opened.

**User bus.** `systemd-run --user` needs `XDG_RUNTIME_DIR` and the user bus. Verified on this host by reading `/proc/<pid>/environ` of the running `planar-realms` unit: `XDG_RUNTIME_DIR=/run/user/1000` is set and
`/run/user/1000/bus` exists, and a transient unit started from another transient unit works.

**Tests** (nothing runs `deploy.sh`, `systemd-run` or the real git of the host): `MUD.Tests/UpdateTests.cs` and `MUD.Tests/UpdateComponentTests.cs` (core: fake runner, fake clock, branch store, branch change, abort),
`MUD.Web.Tests/UpdatePageTests.cs` (presenter states, restart and circuit loss, status service, banner for admins only, page markup),
`scripts/tests/update-scripts-test.sh` (the older wrapper call and the `deploy.sh` lock) and `scripts/tests/update-component-test.sh` (the component flow: up to date, deployed but not running, build failure,
countdown, abort, health failures, lock, kill; fake `deploy.sh`, `systemctl`, `curl`, a temp git remote and a fake core socket).

## Module updates (Modules page; card D of the deploy series)

`/creator/modules` lists the modules of the configured branch and lets an admin update one (**Update module**) or every module that needs it (**Update all modules**). Same lock, same wrapper (`scripts/update-run.sh`),
same audit rule and the same Update-page progress pieces as the core and website updates (card B); the hand-over itself is card C (MODULES 5.3b). API: ADMIN_API "Module updates".

**Status of a module** (core's `ModuleDeployment.Classify`, over the manifest of `current`, `running/modules/<name>.json`, the head's source tree for the module and the folder on disk):

| Status | Meaning | Update button |
|---|---|---|
| In place and up to date | the deployed source tree is the head's; the process runs the deployed commit | no |
| Out of date | the deployed source tree differs from the head's (the page shows both short shas, commits behind, changed paths) | yes |
| Not deployed | in the branch, no folder at `<current>/modules/<name>/<name>` and not in the manifest | yes |
| Wrong place | a folder exists but not that path (another spelling, `MUD.Modules.<X>` as the folder), or the file is not executable | no (a deploy fixes it) |
| Deployed, not running the deployed build | up to date on disk, but the process runs another commit (it was never handed over) | yes (hand-over only, no build) |
| Not in the repo (orphan) | deployed or known to core, but the branch has no such module | no |
| Unknown | the repository was never read (unreachable): no module is called an orphan then | no |

**The flow** (`update-run.sh <branch> <stamp> module:<n> | modules:<a>,<b> <countdown> <hand-over-only list or ->`; names checked against `^[a-z0-9_]+$` again in the wrapper; phases `check, build, verify, place, handover, health`;
the progress file is `<deploy root>/module-update.json`, mode 600, one result per module):

1. **check**: one fetch of the branch; the head must be readable. A module that is not in the head fails here.
2. **build**: `deploy.sh --component modules:<a>,<b> --build-only`: ONE pass for all targets, ONE new release folder (everything else hard-linked from `current`), the manifest records each module's commit and source tree.
3. **verify**: every built module must have an executable at `modules/<n>/<n>` that answers `--describe` with its own name and the current contract version. Any failure here, in the build, or in the place step stops the operation with state
   `failed` and NOTHING changed: `current` stays, no process is touched (all-or-nothing for the build).
4. **place**: `deploy.sh --cutover <release>` switches `current` ONCE. No unit is restarted: core, web and telnet keep running their old files.
5. **handover**: the wrapper sets phase `handover` and waits for core. Core's `ModuleUpdateDriver` (a 1 s timer in `MUD.Main`, only when updates are enabled) sees an operation of ours in this phase (its unit name must match the status
   file's and the component text must pass the name checks), and for each target in alphabetical order, one at a time, each finished before the next: a module that is not enabled, or not running, is **placed only**
   ("Deployed; not enabled, not started." / "Deployed; not running. ..."); a running enabled one goes through card C's hand-over (start new, verify Ready, switch, stop old; core records it in `operations.json`).
   Core writes `<deploy root>/module-handover.json` (mode 600, rename) with the per-module results and `done`. A failed hand-over leaves THAT module on its old build; the others are still handed over.
   If core does not answer within `MUD_UPDATE_HANDOVER_TIMEOUT` (default 200 s per module + 60) the modules are failed at `start-new`; the new release stays in place.
6. **health**: each module that was handed over must have a running record with the new commit; otherwise it is failed at `health`.

End states: `ok`; `partial` (some modules failed after the switch; the others are updated; exit 1); `failed` (nothing was updated, or every hand-over failed). The wrapper never rolls back by itself: a failed module keeps serving its old build because
the hand-over never switched it, and the new release being `current` is harmless (a later core restart would start the new build; see "Rolling back"). "Hand-over only" targets (status Deployed-not-running) skip build and place and just hand over.
A SIGTERM during the wait ends the operation as failed, not running.

**Security**: the request is a module name (or nothing); targets are recomputed by core from a fresh fetch; argv only; audit before launch; one operation at a time (`update.lock` and the status file); admin on both layers; every line read from the
files, the build output or a process is run through `UpdateManager.FilterLine` (secrets, tokens, connection strings); files are mode 600 and written by rename.

**Not verified:** a real module update on the live host (a real `dotnet publish` of a module through the wrapper, a real `systemd-run` unit, a hand-over of Desert or Temple with players, `module-handover.json` between the real
core and the wrapper). The wrapper was run against a fake `deploy.sh`, a fake core and a temp git remote (`scripts/tests/update-module-test.sh`), core against fakes (`MUD.Tests/ModuleUpdateTests.cs`), the page against a fake
core (`MUD.Web.Tests/ModulesPageTests.cs`) and its HTML in headless Chromium with the real CSS. The live `current` has no `modules/` folder until a deploy by the new script produces one, so every module reads "Not deployed" there
and the first update would build, place and start nothing for modules that are not running.

## Triggering deploys after merges to `hermes`

Deploys are never automatic on merge; something has to run the script.

- **Maintainer, by hand:** `scripts/deploy.sh` after a PR is merged to
  `hermes`.
- **Hermes cron job:** schedule a job on this host that runs, for example,
  every 15 minutes:

  ```bash
  cd ~/Repos/MUD && git fetch -q origin hermes && \
    [ "$(git rev-parse --short=10 origin/hermes)" != "$(cut -d' ' -f2 ~/.local/share/mud/current/RELEASE 2>/dev/null)" ] && \
    scripts/deploy.sh hermes
  ```

  `current/RELEASE` holds `<ref> <short sha>`; the comparison above makes
  a deploy happen only when `hermes` has moved. Check CI status on the
  merge commit first if deploys should be gated on a green build.
  The job needs the same environment as an interactive shell for
  `systemctl --user` (`XDG_RUNTIME_DIR=/run/user/$(id -u)`) and for
  `dotnet` in `PATH`.

## Not verified

The script was syntax checked and passed `shellcheck`; the rollback path
was exercised against a stub `systemctl` in a scratch directory. The
publish, symlink switch against a real service and the systemd unit have not been run
on a host. Verify them on the first real deploy.

The web additions (`web/` publish, `planar-realms-web.service`, conditional web restart) were
checked with `bash -n`, `systemd-analyze --user verify` (only complaint: the binary does not
exist yet because nothing is installed) and a local `dotnet publish` of `MUD.Web`. The unit has
never been started, and `deploy.sh` has not been run end to end with the web step.

### Deploy records and component deploys (card A of the deploy series)

Tested with fakes only: `scripts/tests/deploy-components-test.sh` (fake `dotnet` and `systemctl`, a temp git repository and a temp deploy root: manifest contents, the stamp
arguments, component reuse with hard links, build-only versus cutover, prune protection, argument refusals, the lock, a legacy base release) and `MUD.Tests/DeploymentFoundationTests.cs`
(real git against repositories built in the test). A real `dotnet publish` was run once with the stamp arguments to confirm that `--describe` reports the stamp.

**Not verified:**

- A real component deploy on the live host (real `dotnet publish` of one component into a hard-linked copy, a real switch, real restarts). The live release also has no `manifest.json` and no
  `modules/` folder (deployed by the old script), so the first component deploy there starts from a legacy base; the first full deploy writes the first real manifest.
- Telnet reconnect behaviour on the live host when core restarts alone (checked in code and unit tests only: `ReconnectingCoreApi` ends sessions with "world is restarting" and reconnects with backoff).
- That the web and telnet source-tree lists above (`MUD.Data` for web; `MUD.CoreApi*` for telnet) match what those projects reference. They are taken from the `.csproj` references on `hermes` today.
- `RunningRecord` in the running services (the web `ApplicationStarted` hook, the telnet and core calls) and the module `ModuleBecameReady` hook were built and unit tested, not started as services.
- The `systemd` side: the units were not changed; no transient unit was started.
- `SystemGitRunner` against a real network remote (the tests fetch from local repositories).

### Module hand-over (card C of the deploy series)

A running module can be replaced by the build in the new `current` release without restarting core (MODULES 5.3b, `StartModuleHandOver`, ADMIN_API "Modules"). `scripts/deploy.sh --component module:<name>` (or a full
deploy) puts the new build in a NEW release folder; after `--cutover` switches `current`, an admin hands the running module over: core starts the new process from `<current>/modules/<name>/<name>` on standby,
and only when it is Ready points the game at it on the game thread and ends the old process. Core writes its progress into `operations.json` (`kind` handover, phases `start-new`, `switch`, `stop-old`) with the same
lock the scripts use; a core that ended mid-hand-over leaves an entry `running`, which the next core start marks `failed`. The deploy root is `WorldSettings:Update:DeployRoot`. A core restart (full deploy or Update Core)
starts every module from `current` as before, so the hand-over is for changing one module while the world keeps running; the live `current` of today has no `modules/` folder (old script), so nothing can be handed over
until a deploy by the new script has produced one.

Tested with a fake game thread and real shell-script modules over a real socket (`MUD.Tests/ModuleHandOverTests.cs`), the dispatcher with real gRPC streams (`ModuleDispatchTests`), the admin API with a fake module control
(`AdminApiTests`) and the real Hello module in process (`HelloModuleTests`). **Not verified:** a hand-over in the live world, with the real Desert or Temple state and players present; a hand-over of a module published
for .NET (`dotnet module.dll`) rather than a script; `systemd` stopping core while a hand-over runs; the Before-in-flight behaviour under real load (tested with one delivery); the website progress display (card D).

### The Update page (card B of the deploy series)

Tested with fakes only (see "Tests" above). Not verified: a real update started from the page, the real countdown with players connected, the live restart of core and of the website, the
behaviour of the web circuit and of `ShutdownCoordinator` under a real `systemctl restart`, the telnet reconnect, and the 360px layout in a browser.
