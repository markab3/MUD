# Planar Realms — Configuration

## 1. Runtime configuration

Configuration comes from the **environment** (secrets and per-host values)
and `MUD.Main/appsettings.json` (non-secret defaults, copied next to the
executable). Nothing secret is committed.

| Setting | Source | Default | Notes |
|---|---|---|---|
| Mongo connection string | env `MUD_MONGO_URI` | none, **required** | `MUD.Main` prints a clear error and exits 1 if unset or blank |
| Database name | `WorldSettings:DatabaseName` | `testmud` | used by `Program`, `World` and the repositories |
| Telnet bind address and port | not a core setting | | core has no telnet listener since card P7-3; see `MUD_TELNET_BIND_ADDRESS` and `MUD_TELNET_PORT` of the telnet host in DEPLOYMENT.md |
| Start room | `WorldSettings:StartRoomKey` | required | see ROOM_FILES.md |
| Content directory | `WorldSettings:ContentDirectory` | `Content` | relative to the executable |
| Import on startup | `WorldSettings:ImportOnStartup` | `false` | The database is the source of truth. Set `true` only to import the content directory at every start; see "Importing area files" below |

Which project reads what: `MUD.Main` reads every setting above and is the only place
that does. The telnet limits (`MUD_*` variables read by `TelnetLimits.FromEnvironment`
in `MUD.Telnet`) configure the telnet host (`MUD.Telnet.Host`); `MUD.Main` passes the login-throttle
numbers from them to the throttle in `MUD.Core`, so telnet and any later front end
share one throttle. Bind address and port belong to the telnet host only.

The old `--db` command-line option is gone: the connection string is never
accepted on the command line (it would show up in `ps` output).

Local run:

```bash
MUD_MONGO_URI="mongodb://localhost:27017" dotnet run --project MUD.Main
```

### Importing area files (manual, one-off)

Since V2 (D39, D41) the database is the only source of truth and the area YAML
files are an optional, manually triggered import and export format. There is no
recurring sync, so `WorldSettings:ImportOnStartup` defaults to `false`, both in
`WorldSettings` and in `MUD.Main/appsettings.json`. If the setting is missing or
not a valid boolean, `MUD.Main` also treats it as `false`.

To load a content file into a fresh or existing database:

1. Put the area file in the content directory (`WorldSettings:ContentDirectory`,
   default `Content`, relative to the executable).
2. Log in as a creator and run `import <area> [dry] [replace]`. `dry` reports what
   would change without writing. Only authored definition fields are written;
   items and other runtime state are kept. A behavior entry whose hook, module
   and type already exist on the stored room is reported and skipped unless
   `replace` is given, so an import never silently overwrites.
3. `export area <prefix>` and `export room <full key>` write the other direction.

Setting `WorldSettings:ImportOnStartup` to `true` makes `World` import every
`*.yaml` file in the content directory at each start. That is the old behavior,
kept only as an explicit opt-in (for example to rebuild a throwaway database).

### The service environment files

The systemd unit reads two optional/required files in the service user's
`~/.config/mud/`:

- `mongo.env` (required, mode 600, created by the maintainer's install
  script): `MUD_MONGO_URI=mongodb://user:password@localhost:27017/?authSource=admin`
- `telnet.env` (optional, read by the telnet unit): `MUD_TELNET_BIND_ADDRESS=...` and/or `MUD_TELNET_PORT=...`

Neither file is in the repository. Never commit a connection string.

## 2. Build

- `build.ps1`:

  ```powershell
  dotnet publish ./MUD.sln --self-contained -r linux-x64
  ```

- CI: AppVeyor (`appveyor.yml`) — master branch only; restore +
  `build.ps1`; zips publish output. The test step is commented out
  (no tests exist).
- Target framework `net8.0` in all projects.
- **Content assemblies must land next to the executable:** `World`
  `Assembly.LoadFrom`s `MUD.Core.dll` and `MUD.PlanarRealms.dll` from
  the output directory. `MUD.PlanarRealms` is not a csproj reference of
  `MUD.Main` — publish must include its DLL or the content scan misses it.

## 3. Deployment

See [DEPLOYMENT.md](DEPLOYMENT.md): `planar-realms.service` (systemd user
unit) and `scripts/deploy.sh` (versioned releases, `current` symlink,
rollback).

- Core listens on no TCP port; the telnet host listens on TCP 7680 by default (`MUD_TELNET_PORT`). No Dockerfile. No TLS.
  Console stdout is the only log output; journald captures it.

## 4. Operational notes

- **Stop/shutdown in-game:** admin command `shutdown` (see
  `MUD.Core/Commands/Admin/`); host-console `q` also quits the process.
- **Pre-login protocol:** `connect <user> <pass>`, `create <user> <pass>`,
  `who`, `quit` — handled outside the command system in `Program.cs`.
- **Host-console debug keys** (main thread): `b` broadcast a line,
  `c` color test, `t` terminal-type subnegotiation, `q` quit.
- **World content is in MongoDB, not code.** There is no seed script in
  the repo; a fresh database has no rooms. The single code-defined room
  (`TowerOfAellioc_1`) must be inserted into Mongo by other means.

## 5. Local development quick start

A reachable MongoDB is required at boot (the client is constructed first
and the boot sequence issues a read against the configured database).
The boot check against the `players` collection is a no-op read
(`FirstOrDefault`, no failure path).

```bash
MUD_MONGO_URI="mongodb://localhost:27017" dotnet run --project MUD.Main
```

Note a collection-name discrepancy: the boot check reads collection
`players` while `PlayerRepository` uses `player`. The `players` name is
vestigial (seed-code era); treat `player` as the real player collection.

## 6. Collection names (current)

| Collection | Used by |
|---|---|
| `player` | `PlayerRepository` (configured database, default `testmud`) |
| `room` | `RoomRepository` (configured database, default `testmud`) |
| `players` | boot-time no-op read only — not a real collection |

## 7. Website Update button (`WorldSettings:Update`)

Core reads these keys from `appsettings.json` and from environment variables with the `MUD_` prefix (`MUD_WorldSettings__Update__Enabled=true`; the environment wins, and a
deploy replaces the release's `appsettings.json` but not the unit's environment). Disabled by default; the shipped file has `Enabled: false` and empty paths (empty = the default
below). The owner enables it in a systemd drop-in on the live host (`~/.config/systemd/user/planar-realms.service.d/update.conf` with `[Service]` and
`Environment=MUD_WorldSettings__Update__Enabled=true`; never in the repository), then runs `systemctl --user daemon-reload` and restarts `planar-realms`.

| Key | Default | Meaning |
|---|---|---|
| `WorldSettings:Update:Enabled` | `false` | Whether the Admin > Update page may start an update. Off: the page says it is not configured. |
| `WorldSettings:Update:RepoPath` | `~/Repos/MUD` | Absolute path of the checkout holding `scripts/deploy.sh` and `scripts/update-run.sh`. |
| `WorldSettings:Update:Ref` | `hermes` | The older name of `Branch` (used when `Branch` is empty). |
| `WorldSettings:Update:CountdownSeconds` | `30` | Seconds of warning before Update Core restarts the game; held to 10..300. The warning is repeated at 20/10/5/4/3/2/1 seconds before (scaled for other lengths). |
| `WorldSettings:Update:DeployRoot` | `~/.local/share/mud` | The deploy root (releases, `current`, `update-status.json` (the current update run, `UpdateRun`), `update-logs/`, locks). |
| `WorldSettings:Update:Repo` | the `origin` of `RepoPath` | Where core's repository inspector fetches from (deployment status only; never used to start an update). |
| `WorldSettings:Update:Branch` | `hermes` | The DEFAULT branch every comparison and update uses (a branch an admin set on the Update page, stored in `<deploy root>/update-settings.json`, wins). Must match `^[A-Za-z0-9._/-]+$`, no leading dash, no `..`, at most 100 characters; else `hermes`. |

An invalid ref or path, or a missing script, counts as "not configured". See specs/DEPLOYMENT.md "Updating from the website".

## 8. Claude usage page (`WorldSettings:Usage`)

The Admin > Usage page shows the Claude plan usage history from a log file that a cron job outside this repository appends to (one JSON line per sample: `{"ts": <epoch seconds>, "pct": {"session": 3.0, "weekly_all": 67.0}, "resets": {"session": "<ISO 8601 UTC>", "weekly_all": "<ISO 8601 UTC>"}, "queue": <integer>}`). `resets` (the time each limit resets, per kind) and `queue` (the number of Kanban cards in flight or waiting for the usage gate) are optional and are written by the same script, `~/.hermes/scripts/kanban_usage_gate.py`, outside this repository; older lines have neither and the page then shows no reset time and `Kanban Queue Items: unknown`. Nothing in this repository writes the file or needs configuring for the two fields. Core only **reads** the file; it never calls Claude and never holds the Claude login. The path comes from configuration and is never baked into the repository.

| Key | Default | Meaning |
|---|---|---|
| `WorldSettings:Usage:LogPath` | empty | Absolute path of the usage log. Empty = not configured: the page says "Claude usage is not configured on this host." A path whose file does not exist yet shows "No usage samples yet." |

The owner sets it on the host in a unit drop-in, the same way as the Update settings (`~/.config/systemd/user/planar-realms.service.d/usage.conf`, never in the repository), then `systemctl --user daemon-reload` and a restart of `planar-realms`:

```
[Service]
Environment=MUD_WorldSettings__Usage__LogPath=/home/mark/.hermes/kanban/usage_log.jsonl
```

Core runs as the same user as the cron job, so it can read the file. See ADMIN_API.md "Claude usage".
