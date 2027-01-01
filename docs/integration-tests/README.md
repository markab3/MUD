# Integration tests: how to run them

This folder holds one record per feature (`<feature>.md`, with the case ids, expected and observed results and a status) and the index
[COVERAGE.md](COVERAGE.md). There are three kinds of run behind those records.

## 1. In-memory integration passes (the default `dotnet test`)

Typed commands against real `Player`, `Room` and `World` objects with fake repositories. No Mongo, no network. They run in the normal test run:

```
dotnet test MUD.Tests --filter <FeatureName>IntegrationTests      # one feature, for example GetDropInventoryIntegrationTests
dotnet test MUD.sln                                               # everything; the RealMongo tests below are skipped
```

## 2. RealMongo tests: a real database and the real gRPC wire

`MUD.Tests/RealMongo/RealMongoTests.cs` (category `RealMongo`). `RealMongoCore` (same folder) is the one reusable fixture. It starts

- a throwaway `mongod` (the flags of `scripts/e2e/run.sh`: own temp `--dbpath`, `--bind_ip 127.0.0.1`, a free port chosen by the operating system, never 27017),
- the real core, `MUD.Main.dll` from the test output directory, in its own run directory, token file, content directory (a copy of `MUD.Main/Content`
  plus the test area files) and database name, with `MUD_MONGO_URI` pointing at the throwaway mongod (the live value is never read), no module processes,
  no website and no telnet host,

and stops and deletes all of it afterwards. The tests then use the two services of the core exactly as the front ends do: the **Session** service on
`frontends.sock` (a logged-in character types lines, `GrpcCoreApi` of the telnet host) and the **Admin** service on the same socket (the technique of the
website's `CoreClient`), and read the stored documents back from Mongo with the driver. Characters are seeded with `scripts/seed-admin.sh`.
Restarting the core against the same database is `RestartCore`.

Needs: `dotnet` 8, `mongod` on `PATH`, `bash`, the `mongo` or `mongosh` shell (for `seed-admin.sh`). It needs no login and touches no live service.

```
cd <repository>
MUD_REALMONGO=1 dotnet test MUD.Tests --filter "Category=RealMongo"
```

Takes about four minutes (25 tests, of which 1 is skipped for AW-F1; each starts the core at least once). Without `MUD_REALMONGO=1` every RealMongo test is reported as skipped, so a plain
`dotnet test` needs no Mongo. The CI run (`.github/workflows/ci.yml`) has no Mongo and also excludes the category: `--filter "Category!=RealMongo"`.
To see what a test stored, add `--logger "console;verbosity=detailed"`: the tests print the documents they read. The core's log of the last start
is `core.log` in the temporary work directory `mud-realmongo-*` under `$TMPDIR` (removed when the run ends).

| Test | Cases |
|---|---|
| `NT21_IE33_StartupImport_...` | NT-21, IE-33 |
| `NT20_NpcTemplatesOverTheAdminWire_...` | NT-20 (the gRPC wire) |
| `AS50_ChangedPassword_...` | AS-50 |
| `IE30_to_IE34_ImportAndExportAgainstTheRealRoomStore` | IE-30, IE-31, IE-32 (part), IE-34 |
| `GDI_CON_Persistence_...` | the persistence cases of get-drop-inventory.md and containers.md |
| `PurseShopAndBank_StoredShapeAfterASaveAndAReload` | purse, shop stock, bank vault and balances |
| `STF1_SKF1_...` | ST-F1, ST-06b, SK-F1, SK-08 against the real store |
| `ModulesRealProcessTests` (`MOD01_...` to `MOD12_...`) | MOD-01 to MOD-12 of [modules.md](modules.md): real module processes started by the core, needs `dotnet` and the built module projects |
| `AdminApiWireTests` (`AW01_...` to `AW14_AW15_...`, `AW10b_...` skipped) | AW-01 to AW-15 of [admin-api-round-trips.md](admin-api-round-trips.md) |
| `CoreStartupConfigurationTests` (`CF01_...` to `CF13_...`) | CF-01 to CF-13 of [core-startup-and-configuration.md](core-startup-and-configuration.md): the real core process started with different environments; every process gets its own run directory, deploy root and database and no inherited `MUD_*` variable |
| `TelnetHostRealMongoTests` (`TF70_...` to `TF72_...`) | TF-70 to TF-72 of [telnet-front-end.md](telnet-front-end.md): starts the real `MUD.Telnet.Host.dll` as its own process next to the core (the only test that does) and plays through a raw TCP client |

## 3. The end-to-end harness (website in a browser)

```
cd <repository>
E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh                       # all default phases, about 10 minutes
E2E_PHASES=npcs E2E_SKIP_GEN=1 E2E_OUT=<dir> bash scripts/e2e/run.sh                      # only the NPC template pages (NT-20), a few minutes
```

It starts its own throwaway mongod (27391), core, website (5391, 5392) and telnet host (7691), seeds two accounts with random passwords kept in its
environment, and drives headless Chromium with `scripts/e2e/driver.mjs`. The report is `$E2E_OUT/report.md`. Run it in the background and read its log.
See [website-e2e.md](website-e2e.md).
