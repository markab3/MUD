# Command catalogue (card t_f9ca1102)

A read-only list of every command, grouped by where it comes from, with its category and help text. Website: `/creator/commands` (specs/WEB.md "Commands page").
Admin call: `ListCommands` (specs/ADMIN_API.md "Command catalogue"). It mirrors the behavior catalogue (specs/BEHAVIOR_CATALOGUE.md) and shows what exists; it never shows who knows a command.

## Where the list comes from (one path)

`World` builds `AdminApi` with a supplier of `AllCommands.Commands.Values`. `AllCommands` already holds every command of the four sets (Default, Learned, Creator, Admin),
so `ListCommands` reads that one set on the game thread and groups it. Anything registered into `AllCommands` later, such as commands a module declares, is listed with no change to the call.

## Source of a command

`ICommand` gained two members with defaults, so no existing command had to change for them:

| Member | Default | Meaning |
|---|---|---|
| `string Module` | empty | The module that provides the command; empty means built into core. This is the grouping key. |
| `string SourceFile` | empty | The file of the command class, repo-relative with `/`. |

Core commands set `SourceFile` with `MUD.Contracts.SourcePaths.Capture()`, the same mechanism as `BehaviorInfo.SourceFile`; each core command class carries one line
`public string SourceFile { get => MUD.Contracts.SourcePaths.Capture(); }`, so the path is the class's own file (`GenerationCommands.cs` holds three classes and the abstract base declares it once, so regen and update show that file).
A command that does not say (a test double, `AnonymousCommand`, a future module command that has not been given one) has an empty `source_file`, and the page shows "path not provided".
A path that is not a safe relative one (`SourcePaths.IsSafeRelative`) is sent empty. `Module` is not set by any command today. Until a module can declare commands, only core has any and
each module shows "This module provides no commands." The card that adds module commands sets `Module` (and `SourceFile`) on those commands.

## Not covered

- Who knows a command (`Living.KnownCommands`) and whether a command is learned by anyone: not shown by design.
- Exit commands made by rooms (`AnonymousCommand`) are not in `AllCommands` and are not listed.
- Not verified here: the gRPC wire between core and web (both ends compile against the same proto and are tested with fakes), a live module command, and a browser run on a phone.
