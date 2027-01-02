# Integration tests: command catalogue (`ListCommands`, the `/creator/commands` page)

Pass 2027-01-02 #2 (card t_ae1aa74a, branch idletest-2027-01-02-2). Automated in `MUD.Tests/CommandCatalogueIntegrationTests.cs` (core side, CC-01 to CC-10)
and `MUD.Web.Tests/Components/Pages/CommandCatalogueWebIntegrationTests.cs` (website side, CC-30 to CC-33).

Why this feature: it had no row in COVERAGE.md (the admin API pass lists the rpcs it did not cover; `ListCommands` is not among its cases, and neither
`CommandCatalogueTests` nor `CommandsPageTests` checks the catalogue of the **real** command set: the unit tests use three hand made commands and a
hand made reply). Every other feature was covered or has findings that wait for the owner, so a not-covered feature was picked, as the card asks.

Setup, core side: a real `World` (built as in the other passes, with an unreachable Mongo address that is never used), so its `AllCommands`,
`DefaultCommands`, `CreatorCommands` and `AdminCommands` are the ones the dependency container finds in the real assemblies; the real `AdminApi`
with a real login token and role check, given the same supplier as `AdminHost.CreateAdminApi` (`() => world.AllCommands.Commands.Values.ToList()`);
three real `Player` objects (plain, creator, admin) in a real room that type lines (`help`, `commands`, `teach`). Setup, website side: the same real world and
the same `AdminApi` catalogue step (`BuildCommandCatalogue`, called by name on an instance made without its constructor, because the token check in front of it
is covered by CC-10), handed to the real `Commands` page and `CommandsPresenter` through `ICommandClient`. Only the gRPC hop is replaced. No Mongo, no
network. Sources of expected results: `specs/COMMAND_CATALOGUE.md`, `specs/ADMIN_API.md` "Command catalogue", `specs/WEB.md` "Commands page", the help
text of each command. Run: `dotnet test MUD.Tests --filter CommandCatalogueIntegrationTests` and
`dotnet test MUD.Web.Tests --filter CommandCatalogueWebIntegrationTests`.

One change outside the new files: `MUD.Web.Tests/MUD.Web.Tests.csproj` gained a reference to `MUD.PlanarRealms`, because `World` loads `MUD.PlanarRealms.dll` from
its own folder and printed a FileNotFound exception in the website test project (it did not change the command set: that assembly has no command class).

Result of the run on 2027-01-02 (hermes at b034c53 plus this branch): core side **10 passed**, website side **4 passed**, 0 failed, 0 skipped.
**No findings.** Observation CC-O1 below, no card.

One correction of my own test before the final run: the first version of CC-03 required every keyword to have no whitespace, and failed on `check balance`
(`BalanceCommand` has the keyword `check balance` on purpose, see its help text). That was a wrong expectation, not a defect; CC-03 now requires a trimmed lower case keyword.

## Core side

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CC-01 | nothing is lost or doubled | real world; a creator asks `ListCommands` | one group (`core`, no module is registered); one entry per distinct command of `AllCommands` (more than 60), first keywords unique, each entry carries all the keywords of its command in the command's order | as expected | passed |
| CC-02 | categories and order | same reply | entries sorted by first keyword (case-insensitive); the Default, Creator and Admin entries are exactly the first keywords of `DefaultCommands`, `CreatorCommands`, `AdminCommands`; `look` is Default, `clone` Creator, `promote` Admin | as expected | passed |
| CC-03 | every entry is usable by the page | same reply, each entry against its real command | help text not empty and equal to the command's own; keyword trimmed and lower case; `source_file` set, the file exists in the repository and declares the command's class | as expected | passed |
| CC-04 | no word is lost to a clash | every keyword of every command against `AllCommands` | each keyword is answered by its own command (`CommandSource.AddCommand` keeps the first and drops a later clash silently) | no clash | passed |
| CC-05 | the catalogue says what `help` says | a player types `help quit/look/get/say`, a creator `help cd/clone` | the game's help output contains the catalogue's help text of that command | as expected | passed |
| CC-06 | category means who can reach it | for each keyword of each entry: `ResolveCommand` for a plain player, a creator, an admin | Default: all three; Creator: creator and admin, not the player; Admin: admin only; Learned: nobody who has not learned it | as expected | passed |
| CC-07 | `commands` agrees | an admin types `commands`; a player types `commands` | the Default, Creator and Admin sections hold every first keyword of that category of the catalogue; the player sees no Creator or Admin section | as expected | passed |
| CC-08 | over the wire | the real reply is serialised and parsed back (protobuf) | equal to the original; no help text longer than 4000; a help text keeps its `\r\n` | as expected | passed |
| CC-09 | a module command | a `ModuleCommandProxy` for `thievesguild` (`pickle`, `brine`) registered in `AllCommands`; the supervisor lists `thievesguild` (Ready) and `desert` (Stopped); a creator teaches Pat `pickle` | groups `core`, `module:desert` (not started, empty), `module:thievesguild` (running) with the one entry, category Learned, no source file; not listed under core; before `teach` neither the player nor the creator resolves `pickle`; after it Pat does (the proxy) and the creator still does not | as expected | passed |
| CC-10 | access and repeatability | creator asks twice; a plain player asks | both answers equal; the player gets `Forbidden` | as expected | passed |

## Website side (real commands, real catalogue step, real page)

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| CC-30 | the page shows the real set | creator opens `/creator/commands` | group `Built into the game`; one collapsed entry per real command; the count text and the count at the right of the bar equal the number of commands; no module group | as expected | passed |
| CC-31 | titles and escaping | same page | every entry title is all its keywords joined by `, `; the help of `help` shows `Syntax: help <command>` as text (the page HTML holds `&lt;command&gt;`, never a tag) | as expected | passed |
| CC-32 | the category choice | presenter over the real reply | the counts of Default, Learned, Creator and Admin add up to the whole; `promote` is under Admin; `terraform` (filter) under Creator; a creator command is not in Default | as expected | passed |
| CC-33 | files | same page | every distinct `source_file` is shown in a `<code>`; none says `path not provided` (every real core command declares its file) | as expected | passed |

## Not executed

| Id | What | Why |
|---|---|---|
| CC-40 | the catalogue over the real gRPC wire from a running core, with the module processes really started (module commands come from `DeclareCommands` of a real module) | needs the RealMongo fixture plus module processes; the module side of the catalogue is covered by the modules pass (`ModulesRealProcessTests`, which proves the `hide` proxy is registered) and CC-09 here registers a proxy by hand. Not run in this pass |
| CC-41 | the page in a browser: the category buttons, the live filter, the 360 px layout | the default run of `scripts/e2e/run.sh` has no step that visits `/creator/commands` (see the harness note below) |
| CC-42 | commands an item supplies (`zap`, `use`) and exit commands | by design they are not in the catalogue (`specs/COMMAND_CATALOGUE.md` "Not covered"); CC-01 shows only `AllCommands` is listed |

## End-to-end harness

`E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh`, run on 2027-01-02: started and finished on its own, **53 of 55 steps passed**;
the 2 failures are `map view` on both viewports, the known WE-F1 of the website pass (two rooms at one coordinate), not related to this feature and not counted
against it. No step visits `/creator/commands` (CC-41). The live running records under `~/.local/share/mud/running/` were unchanged by the run (checksums
before and after).

## Observations (no card, the owner decides)

- **CC-O1.** `CommandSource.AddCommand` keeps the first command that claims a keyword and drops a later one silently (it uses `TryAdd`, and the value it returns
  is `false` when a keyword WAS added, the reverse of what the name says; the one caller that could use it, `ModuleDispatcher` line 311, ignores it, so a module
  that declares a word core already owns has that word dropped without a log line; read from the code, not run). CC-04 shows that no two real commands clash today, so nothing is
  lost now, and the test pins that. A new command that reuses a word would vanish from the game and from the catalogue without any message. Hypothesis, not a
  defect: no case fails.
