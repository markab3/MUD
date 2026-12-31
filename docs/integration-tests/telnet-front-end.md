# Integration tests: the telnet front end (connect, login, create, play, limits, protocol, shutdown)

Pass 2026-12-31 #1 (card t_cc540d11, branch idletest-2026-12-31-1). Sources of expected results: `specs/SESSION_API.md` (the front end, sinks, session end),
`specs/CORE_API.md` (authenticate and create results), `specs/CONFIGURATION.md` and `specs/DEPLOYMENT.md` (the telnet host, its limits, "The world is
restarting" for core restarts, decision D29), `specs/GAME_LOOP.md` (the writer per client, logout), the welcome text of `MUD.Telnet.Host/Program.cs`, and the
documented messages of `MUD.Telnet` (`LoginSession`, `PreLoginHandler`, `Client`, `Server`, `TelnetLimits`). RFC 854/855 for the option answers.

Why this feature: it is the only way a player reaches the game and no feature file covered it. `TelnetClientTests`, `TelnetLimitTests`, `LoginSessionTests`,
`CoreLoginApiTests`, `TelnetSessionSinkTests` and `TelnetHostTests` test the pieces with fakes (a fake socket or a fake core, never both real). Earlier passes
(`account-and-session.md`, `communication.md`, ...) typed lines straight into `Player.DataReceivedHandler`, behind a recording sink. **Nothing had driven a
real TCP connection through the real server into the real game.** This pass does, in two ways.

## How it is run

1. **In memory, over a real socket** (`MUD.Tests/TelnetFrontEndIntegrationTests.cs`, helper `MUD.Tests/TelnetPeer.cs`). A raw TCP client connects to the real
   `Server` on a free loopback port. The real `TelnetFrontEnd` gives each connection a session on the real `World` (the `ICoreApi` that core serves; the
   game loop runs on its own thread; real `Player`s in real `Room`s; in-memory repositories, no Mongo). The peer keeps telnet negotiation (`IAC ...`) apart
   from the text, so bytes on the wire can be asserted. Run: `dotnet test MUD.Tests --filter TelnetFrontEndIntegrationTests` (about 60 s: the idle case waits
   for the server's five second sweep).
2. **Real telnet host process, real core, real Mongo** (`MUD.Tests/RealMongo/TelnetHostRealMongoTests.cs`, category `RealMongo`). The test starts the throwaway
   mongod and the real core (`RealMongoCore`) and, new in this pass, the real `MUD.Telnet.Host.dll` as its own process on a free loopback port, talking to
   core over `frontends.sock` (gRPC) as in production. Run: `MUD_REALMONGO=1 dotnet test MUD.Tests --filter FullyQualifiedName~TelnetHostRealMongoTests`
   (about 35 s). Never touches the live database, ports or services.
3. **The end-to-end harness** `scripts/e2e/run.sh` (it starts a throwaway telnet host and drives creator commands through it to generate 48 rooms, then drives the
   website).

Common precondition of the in-memory cases: a world with one room `t.start` (long description `A quiet start room.`), stored characters Ann (password
`secret`) and Bob (password `hunter22`), start room `t.start`, terminal choice `Default`; the limits are the defaults of `TelnetLimits` unless a case names
others; core's login throttle is off unless the case says so.

## Results

Run on 2026-12-31 (hermes at 2485f7e plus this branch).

- In-memory, real socket: **30 passed, 0 failed, 0 skipped**. On the final code the class was run 5 times in a row together with the existing `ServerLifecycleTests`
  (the two share a static in `Server`, TF-O3): 5 of 5 green. One earlier execution of TF-50 failed once (see TF-O2); it did not fail again in 25 single
  executions and 11 full class runs. Three first-run failures were wrong expectations of my own test code, corrected from the code and not from a production
  change: the helper cut the SB terminator wrongly; the fixture left the character's terminal choice empty (TF-O1); an option number written as a plain integer.
- RealMongo telnet host: **3 passed, 0 failed** (TF-70, TF-71, TF-72); the whole RealMongo category with them: 24 passed, 1 skipped (AW-F1, existing), 0 failed.
- Whole `dotnet test MUD.sln --filter "Category!=RealMongo"`: MUD.Tests 3758 passed, 3 skipped (existing skips, none of this pass), 0 failed; MUD.Web.Tests
  1980 passed, 0 failed.
- Harness `scripts/e2e/run.sh`: 55 steps, **53 passed, 2 failed** (`map view` on desktop and phone360: the known WE-F1 of the website pass, nothing to do with the
  telnet front end). The harness reached the telnet host: it logged in and ran creator commands over it and generated 48 rooms (`e2e: generated rooms: 48`).
  It has no step that checks telnet behavior itself (TF-80).
- No findings. Three observations (TF-O1 to TF-O3) and one unexplained single failure (TF-O2).

## Cases

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| TF-01 | the welcome screen on connect | connect | the banner (`Welcome to Planar Realms 0.2`, the help text with connect, create, who, quit), then `No one is logged on.`; one core session is open; nobody is in the world | as expected | passed |
| TF-02 | `who` before login | Ann logs in; a guest connects (told `Ann is logged on.`); Bob logs in; the guest types `who` | the list uses `a and b are logged on.` | as expected | passed |
| TF-03 | an unknown line before login | `dance wildly`, then `who` | `Command dance wildly was not recognized.`; the connection stays open and `who` still works | as expected | passed |
| TF-04 | `quit` before login | `quit` | the server closes the socket and core's session is released (open sessions 0) | as expected | passed |
| TF-10 | prompted login | `connect`, `Ann`, `secret` | prompts `Name: ` then `Password: ` (the server announces `IAC WILL ECHO` before the password prompt and `IAC WONT ECHO` after it); the player is in the room and sees it; the password is never shown back | as expected | passed |
| TF-11 | one line login | `connect Ann secret` | the notice `Note: your password was visible on that line...` then the room | as expected | passed |
| TF-12 | wrong password or unknown name | `connect Ann wrong`, `connect Nobody secret`, then the right one | `Login failed for Ann.` / `Login failed for Nobody.` (the same wording, a name is not confirmed); the connection stays; the right password then works | as expected | passed |
| TF-13 | empty name at the prompt | `connect`, empty line | `Cancelled.`; back to the pre-login commands | as expected | passed |
| TF-14 | login throttle (core's, D43) | 3 failed logins from one address (limit 3), then the right password; then a new connection with the right password | `Too many failed login attempts. Please try again later.` and the socket is closed, the right password does not get in, a new connection from the same address is refused too | as expected | passed |
| TF-15 | a good login clears the count | 2 failures, success, then a second connection with 2 failures and a success | not throttled (the limit is 3) | as expected | passed |
| TF-20 | prompted create | `create`, `Cyrus`, password, confirmation | prompts `Name: `, `Password: `, `Confirm password: `; the character is stored (NameKey, password), stands in the start room, is shown it; the password is never shown; a guest then sees `Cyrus is logged on.` | as expected | passed |
| TF-21 | refused creates | wrong confirmation; a taken name (`create ann ...`, any case); `Zed4`; `Ed`; `Admin` | `The passwords did not match. Type 'create' to try again.`; `There is already someone by the name of ann.`; `Names may only contain the letters A-Z (no digits, spaces or symbols).`; `Names must be 3 to 16 letters long.`; `The name Admin is reserved. Please choose another.`; nothing is stored, nobody logs in, the connection stays | as expected | passed |
| TF-30 | lines after login go to the game | Ann and Bob logged in; `say hello there`; `who` | Bob receives `Ann says: hello there`, Ann does not get the "Ann says" wording, Bob hears nothing of `who`; `who` is now the game's command, not the pre-login reply | as expected | passed |
| TF-31 | `quit` while playing | `quit` | `Thanks for playing!`, the socket closes, Bob sees `Ann leaves the game.`, Ann is out of the world, one session is left | as expected | passed |
| TF-32 | closing the socket without `quit` | Ann's client just disconnects; Ann logs in again | Bob sees `Ann leaves the game.`; Ann is logged out and her session released; she can log in again | as expected | passed |
| TF-33 | second login of an online character | Ann is online; a second connection logs in as Ann | the new connection gets `Reconnecting to your existing session.` and the room; the old one gets `You have been logged in from another location.` and is closed; one Ann in the world, one session; the new connection plays her | as expected | passed |
| TF-34 | `term` on the wire | `save` (Default terminal), `term ansi`, `save`, `term default`, `save` | Default: no `ESC[` and no `%^` tokens; ansi: `ESC[` colour codes and no `%^`; default again: none | as expected | passed |
| TF-35 | `chpwd` over the wire | `chpwd`, old, new, new | echo is turned off for the prompts and the last word is echo on; `Your password has been changed.`; no password is ever shown; afterwards the old password fails and the new one works | as expected | passed |
| TF-40 | an over-long line | limit 50 bytes; Ann types `say ` plus 70 x | `Input line too long (maximum 50 bytes). Goodbye.`, the socket closes, Bob never hears it, Ann is logged out | as expected | passed |
| TF-41 | a line at the limit | `say ` plus 46 y (50 bytes) | accepted and spoken | as expected | passed |
| TF-42 | too many lines | limit 5 lines per 30 s; 8 lines of `who` | `You are sending commands too quickly. Goodbye.` and the socket closes | as expected | passed |
| TF-43 | per address connection cap | cap 2; a third connection; one closes; a fourth | the third gets `Too many connections. Please try again later.` before any welcome and is closed; core has 2 sessions; after a quit the fourth is welcomed | as expected | passed |
| TF-44 | total connection cap | cap 2, per address 5; a third connection | refused with the same message | as expected | passed |
| TF-45 | idle timeouts | idle limits 1 s (pre-login and logged in); one idle guest, one idle player, one player typing `score` every 300 ms | the idle ones get `You have been idle for too long. Goodbye.` and are closed (the idle player is logged out of the game); the active player stays | as expected | passed |
| TF-50 | option refusals (RFC 854) | send `IAC DO NAWS` twice, `IAC WILL 99`, `IAC WONT 99`, `IAC DONT NAWS` | one `IAC WONT NAWS`, one `IAC DONT 99`, nothing else (WONT and DONT are never answered); the option bytes never show up in text | as expected (see TF-O2 for one unexplained earlier failure) | passed |
| TF-51 | terminal type | `IAC WILL TERMINAL-TYPE` | the server asks `IAC SB TERMINAL-TYPE SEND IAC SE` | as expected | passed |
| TF-52 | line endings | `who` ended by CRLF, LF, CR, CR NUL (one write), and CR NUL again as a raw byte write | each ends one line and is answered; no stray empty line is taken as a command | as expected | passed |
| TF-53 | control and 0xFF bytes in a line | `wh` + 0x01 + `o`; `x` + `IAC IAC` + `y` | the control byte is dropped (`who` works); `IAC IAC` is one literal 0xFF byte in the text (`Command x?y was not recognized.`); the connection stays | as expected | passed |
| TF-60 | stopping the server | `Server.Stop()` with a player and a guest | both get `The server is shutting down and your connection will now be closed.` and are closed; the player is logged out and the sessions released; new connections get no welcome | as expected | passed |
| TF-61 | the world stops | `World.Stop()` with a player and a guest | the player gets `The server is shutting down.`, `Thanks for playing!` and the socket closes | as expected | passed |
| TF-70 | the deployed chain: create, play, quit, come back | real telnet host + real core + real Mongo; `create` Tess; `say`; `score`; `quit`; guest `who`; prompted `connect` | the character is stored in Mongo (NameKey, password, `SelectedTerm: Default`, `CurrentLocationId: default.hall`); the player sees the hall and her own `You say: ...`; the farewell closes the socket; the second login works; a guest is told `Tess is logged on.`; after the quit nobody is online | as expected. What the player saw: the welcome, `Name: Password: Confirm password: `, `Saving...`, `[Tess enters Planar Realms]`, the room, `Saved.` (the persistence acknowledgement of the create), `You say: hello from telnet`, the score sheet, `Thanks for playing!` | passed |
| TF-71 | core's login throttle through the host | `MUD_LOGIN_MAX_FAILURES=3` for core; three wrong passwords for a seeded character, then the right one; then a new connection | `Login failed for Thr.` three times; then `Too many failed login attempts. Please try again later.` and a closed socket, also on a new connection | as expected | passed |
| TF-72 | core stops under a connected player (D29) | a player and a guest connected; core gets SIGTERM; core starts again; the host is not restarted | both are told `The world is restarting. Please reconnect in a moment.` and closed; the host process keeps running and reconnects to the new core by itself; the player logs in again and `look` shows the hall | as expected | passed |
| TF-80 | harness `scripts/e2e/run.sh` | `E2E_OUT=$HOME/.hermes/cache/scratch/e2e-out bash scripts/e2e/run.sh` | the harness has no step that types telnet commands to check them; it drives the website. It does use the throwaway telnet host for the generated land | 55 steps, 53 passed; the 2 failures are `map view` (WE-F1, known, not this feature); the generated land step went through telnet (48 rooms) | passed for what it covers; no case for this feature |
| TF-81 | the telnet host started from the published layout under systemd, the unit file | n/a | n/a | not executed: no systemd in the test run and the live unit is never touched (the host was started with `dotnet MUD.Telnet.Host.dll` from the test output, and the harness started the published `MUD.Telnet.Host`) | not executed |
| TF-82 | a client that stops reading (the bounded output queue drops it), half open connections, a killed host, IPv6 clients, `MUD_TELNET_BIND_ADDRESS` other than loopback | n/a | n/a | not executed: needs a slow or hostile socket peer and more than the simple raw client of this pass; the queue and the cutting off are unit tested (`OutboundQueue` in `TelnetClientTests`, `TelnetLimitTests`) | not executed |
| TF-83 | `hide` and learned commands through the telnet host | n/a | n/a | not executed: modules need `DOTNET_ROOT` and the module processes (see modules.md); this pass starts none | not executed |

## Observations (no card)

- **TF-O1.** A character stored without a terminal choice (`SelectedTerm` null) is shown the raw markup tokens on the wire (`%^Bold%^%^Yellow%^Saving...%^Reset%^`),
  because `TelnetSessionSink.SetTerminal(null)` finds no handler and sends the text unconverted. Seen in the first run of TF-34 when my fixture had no terminal choice.
  Both places that create characters set `Default` (`PlayerSessions.DoCreateUser`, `scripts/seed-admin.sh`), so I found no way for a real character to have none; a
  hand made or old document could. Hypothesis that this is harmless; not a finding.
- **TF-O2.** One execution of TF-50 (the third run of that test, a cold build) failed on `Assert.DoesNotContain("\u001f", text)`: the peer's text held a 0x1F
  byte. I could not reproduce it: 25 single executions and 7 full class runs on the same code passed. Not explained. The peer's parser is mine (bytes `IAC DO 31`
  are 0xFF 0xFD 0x1F, so the 0x1F is the option byte), so a fault in the test helper is possible; the assertion message now prints the bytes around a leak if it
  happens again. Unresolved, no card.
- **TF-O3.** `Server._allDone` is a `static ManualResetEvent` shared by every `Server` in the process. Two servers started in one process (the tests `ServerLifecycleTests`
  and this pass run in parallel) share the accept loop signal. In production there is one server per process, so it is harmless there; in the test run both
  classes passed together in 5 of 5 runs. Read from the code, not a test failure.
- The `Saving...` line a player sees right after creating a character, and again for a typed `save`, is the existing `Player.Save` message (see RP-F3 in COVERAGE.md).
- `look` shows the room id (`a small stone hall (default.hall)`) to an ordinary player; the move-and-look pass saw the same and recorded no finding.
