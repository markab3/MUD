# Integration tests: communication (say, tell, chat, who, time)

Pass 2026-12-20 #1 (card t_29f12fd5, branch idletest-2026-12-20-1). Automated in `MUD.Tests/CommunicationIntegrationTests.cs`
(ids COM-nn are in the test comments). Each case types a line into `Player.DataReceivedHandler` of real `Player` objects in real `Room`s of a
real `World` (fake clock, fakes for repositories, no Mongo, no network), so command resolution, argument parsing, delivery and output channel
are all exercised together. Sources of expected results: the command classes' help text (`MUD.Core/Commands/Player/*`), `specs/SESSION_API.md`
channels (`OutputChannel`), `specs/WORLD_CLOCK.md` section 6 (`time`), `specs/STEALTH.md` (talking ends hiding).

Common precondition: Ann and Bob are logged-in players in the hall, Cy is a logged-in player in the cellar; all three are in `World.Players`.
Run: `dotnet test MUD.Tests --filter CommunicationIntegrationTests`.

Result of the run on 2026-12-20 (hermes at 4d0dd30 plus this branch): **22 passed, 2 skipped (open findings), 0 failed**.

| Id | Purpose | Steps | Expected | Observed | Status |
|---|---|---|---|---|---|
| COM-01 | say reaches the room only | Ann: `say hello there` | Ann: `You say: hello there`; Bob: `Ann says: hello there`; both on channel Say; Cy nothing | as expected | passed |
| COM-02 | `'` alias with a space | Ann: `' hi` | same as say | as expected | passed |
| COM-03 | say with nothing | Ann: `say`, `say   ` | `You must provide something to chat!`; Bob hears nothing | as expected | passed |
| COM-04 | 501 characters | Ann: `say` + 501 x | everyone gets 500 characters; Ann also gets the shortened notice | as expected | passed |
| COM-05 | exactly 500 | Ann: `say` + 500 y | not shortened, no notice | as expected | passed |
| COM-06 | tell across rooms | Ann: `tell cy psst` | Ann `You tell Cy: psst`, Cy `Ann tells you: psst`, channel Tell, Bob nothing | as expected | passed |
| COM-07 | tell name case and `t` alias | Ann: `t CY hi` | Cy gets `Ann tells you: hi` | as expected | passed |
| COM-08 | tell unknown player | Ann: `tell Nobody hi` | `Could not find Nobody.` | as expected | passed |
| COM-09 | tell incomplete | Ann: `tell`, `tell cy` | `Tell who what now?`, Cy nothing | as expected | passed |
| COM-10 | tell self | Ann: `tell ann note to self` | Ann gets the received line and the sent line | as expected | passed |
| COM-11 | tell 600 characters | Ann: `tell cy` + 600 z | Cy gets 500; Ann gets the notice | as expected | passed |
| COM-12 | chat is world wide | Ann: `chat anyone around?` | Ann, Bob and Cy each get `(Chat) Ann: anyone around?` on channel Chat | as expected | passed |
| COM-13 | chat empty | Ann: `chat` | refusal, nobody else hears | as expected | passed |
| COM-14 | chat 501 characters | Ann: `chat` + 501 c | 500 to others, notice to Ann exactly once | as expected | passed |
| COM-15 | who grammar, 3 and 1 players | Ann: `who` | `Ann, Bob and Cy are logged on.`; alone: `Ann is logged on.` | as expected | passed |
| COM-16 | who, 2 players | Bob: `who` | `Ann and Bob are logged on.` | as expected | passed |
| COM-17 | talking ends hiding | Ann hides, `say boo` | Ann no longer hidden and told `You are no longer hidden.`; Bob hears the say | as expected | passed |
| COM-18 | time | Ann: `time` | `It is H:00 in the game, and it is day/night.` matching the clock | as expected | passed |
| COM-19 | colour tag in a say | Ann: `say %^Red%^hi` | recorded behavior: the command passes the tag through (the Telnet client strips input, InputSanitiseTests) | `Ann says: %^Red%^hi` | passed (characterisation) |
| COM-20 | unknown command | Ann: `shout hello` | `Command not recognized.`, nothing broadcast | as expected | passed |
| COM-21 | mixed-case keyword runs with its argument (`Say hi`, `SAY hi`, `Chat hi`) | Ann types the line | Bob hears `Ann says: hi` / `(Chat) Ann: hi` (commands resolve case-insensitively, so the line is accepted as say/chat) | Ann gets `You must provide something to chat!`, nobody hears anything | **failed**, now **fixed** (finding COM-F1 fixed with the casekeyword PR), test runs |
| COM-22 | mixed-case tell | Ann: `Tell cy hi` | Cy gets `Ann tells you: hi` | `NullReferenceException` thrown out of the command run | **failed**, now **fixed** (finding COM-F2 fixed with the casekeyword PR), test runs |

## Findings (fixed with the casekeyword PR)

### COM-F1: a command keyword typed with a capital is accepted but its argument is lost (confirmed; FIXED with the casekeyword PR)
- Fix: `StripKeyword` matches the keyword ignoring case; the argument keeps the player's own letters. The text below records the finding as found.
- Expected: `Say hi` behaves like `say hi`. The command source matches keywords case-insensitively (`CommandSource.GetCommandFromInput`, `input.ToLower()`), so the line is
  accepted and queued as the say command.
- Actual: the say/chat command runs with no argument and answers `You must provide something to chat!` (observed for `Say hi`, `SAY hi`, `CHAT hi`).
- Reproduce: `dotnet test MUD.Tests --filter CommunicationIntegrationTests`, then remove the `Skip` argument on `MixedCaseKeyword_RunsTheCommandWithItsArgument`; or in the game type `Say hi`.
- Likely cause (confirmed by reading and by the probe): `CommandExtensions.StripKeyword` (`MUD.Core/Commands/CommandExtensions.cs`) compares with the case-sensitive
  `input.StartsWith(keyword + " ")` / `input == keyword` and returns null when nothing matches, so the argument is null. Not every command is affected the same way: 41 call
  sites use `StripKeyword`; only say, chat, tell were run in this pass. Hypothesis: the others (get, drop, look ...) have the same problem when typed with a capital; not tested.
- Fix card: NOT filed. Making the match case-insensitive in `StripKeyword` is a one-line change but it changes the parsing of every command that uses it (wider behaviour), so by the
  owner rule it waits for the owner.

### COM-F2: `Tell cy hi` throws NullReferenceException (confirmed, same root cause as COM-F1; FIXED with the casekeyword PR)
- Fix: the COM-F1 fix, plus `TellCommand.ParseCommand` returns null (the existing `Tell who what now?` refusal) when the argument is missing. The text below records the finding as found.
- Expected: delivered, or at worst a refusal message.
- Actual: `TellCommand.ParseCommand` does `input.IndexOf(" ")` on the null from `StripKeyword` before its null check, so the exception propagates out of the command run
  (observed in the test harness as an exception from `Player.DataReceivedHandler`). What the live server does with that exception was not examined (hypothesis: logged by the queue or
  the game loop; not verified).
- Fix card: NOT filed. A null guard in `TellCommand.ParseCommand` alone would be the small kind of fix, but it would only turn the crash into a refusal and leave COM-F1's behaviour; the
  proper fix is COM-F1's and goes with it. Left to the owner.

## Observations (no requirement found, not failures)
- `'hi` (apostrophe with no space) answers `Command not recognized.`; only `' hi` works. No spec says either way (the help text for say lists no alias). Many MUDs accept `'hi`.
  Left as an observation.
- `tell` finds the recipient by first word only (`TODO` in `TellCommand`), so names with spaces cannot be addressed. Known in code.

## Not executed
- `scripts/e2e/run.sh`: not executed. Communication has no website surface and the harness needs a throwaway Mongo, node and the playwright package; not attempted in this pass.
- Real Telnet path (line sanitising before the command): covered by existing `InputSanitiseTests`, not repeated.
- Live server behaviour of the COM-F2 exception: not examined (no live service may be touched).
