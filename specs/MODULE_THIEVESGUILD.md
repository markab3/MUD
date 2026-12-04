# The thieves guild module

Project `MUD.Modules.ThievesGuild`, assembly name `thievesguild`, so it publishes as `modules/thievesguild/thievesguild` (D67). Built and published by
`scripts/deploy.sh` by convention; core starts it when `thievesguild` is in `ModuleHost:EnabledModules` (shipped value `desert,temple,thievesguild`).

Files: `ThievesGuildModule.cs` (wiring: name, the one capability, a log line at start if the grant is missing),
`Commands/HideCommand.cs` (the one command: class, keywords, help text, parse and do). No behavior types, no state, no timers, no settings.
The module is assumed to be running and available (MODULES 5.4).

## Purpose

One command, `hide`, of the category `Learned` (MODULES 5.4, CORE_API 2.3a). A thief who types it goes into the hidden state of core (see STEALTH.md).

## Who can hide

A living can hide when `hide` is in its known commands (`Living.KnownCommands`, LIVING_STATS.md). Nothing else is checked, by core or by the module:

- A creator teaches it with the `teach` command (`teach <player name> hide`), or an admin adds `hide` on the player's edit page (the known commands field).
- A living that was never taught it has no record of it: typing `hide` answers "Command not recognized.", and `hide` is in none of its lists (`commands`, `help hide`).
- The guild string on the living (`Living.Guild`, display and `score`) gates nothing. A thief is a thief because `hide` is in its known commands.
- An NPC works the same way: it has the command when its known commands name it.

There is no join command in game (the owner asked for none).

**Retired.** `hide` used to be the behavior `ThievesGuildHide` (a `command.entered` entry on the player) plus a check that the guild was `Thieves Guild`. Both are gone: the behavior class, its
catalogue entry and its tests were removed. A one-time start-up step, `ThievesGuildHideMigration` (`MUD.Core/Repositories`), moves the stored players over: it teaches `hide` to every player whose guild is exactly
`Thieves Guild` and removes `ThievesGuildHide` behavior entries from players. It is idempotent (a second run writes nothing), logs one line with its counts when it changed anything, and is meant to be
deleted, with its call in `MUD.Main/Program.cs`, by a later card once it has run on the live database. It handles stored players only, not NPCs or rooms. When it was written the live database had one player,
no guild set and no `ThievesGuildHide` entry anywhere, so on the live data it changes nothing.

## The command

| Command | Category | Keywords | What it does |
|---|---|---|---|
| `hide` | Learned | `hide` | The line is exactly the verb (any case): the line is handled, the actor is told `You slip into the shadows.` and the module emits `living.conceal` for the actor named by the delivery (never a name from the line). Any other line, including `hide sword`, is not taken, and core answers "Command not recognized." |

Hiding while already hidden is handled with the same message: core's `living.conceal` is idempotent and the module keeps no state.
The message is the handled verdict's message, which core shows the actor, so the module needs no `emit:message.send` grant.
`help hide` (for a living that knows it) shows the help text from the module's declaration.

While the module is down or restarting the command stays known and answers "That command is unavailable right now." (MODULES 5.4). A hand-over repoints it to the new build with no gap.

## Capability and the grants file

The module requests exactly one capability: `emit:living.conceal`. The owner adds it to `~/.config/mud/module-grants.yaml`:

```yaml
modules:
  thievesguild:
    - emit:living.conceal
```

(next to the entries of the other modules, as in MODULE_DESERT.md). This card does not touch the file, and the command path needs no capability beyond it. Until it is there the module cannot hide
anyone: at start it logs one line naming the missing capability, and it answers every `hide` as not taken, so the living hears "Command not recognized." Core reads the grants file when a module
connects, so restart the module (or core) after changing it.

## What hide does and does not do

Does: puts the thief into the hidden state; the others in the room no longer see or find them (STEALTH.md has the exact rule).
Does not: reveal anyone (core reveals on move and on say, tell and chat), keep any record of who is hidden, roll any skill or chance, or check the room.
See [STEALTH.md](STEALTH.md).
