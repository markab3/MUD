# The thieves guild module

Project `MUD.Modules.ThievesGuild`, assembly name `thievesguild`, so it publishes as `modules/thievesguild/thievesguild` (D67). Built and published by
`scripts/deploy.sh` by convention; core starts it when `thievesguild` is in `ModuleHost:EnabledModules` (shipped value `desert,temple,thievesguild`).

Files: `ThievesGuildModule.cs` (wiring: name, the one capability, a log line at start if the grant is missing),
`Behaviors/ThievesGuildHideBehavior.cs` (the one behavior: class, catalogue metadata, handler). No state, no timers, no settings.

## Purpose

One command, `hide`, for members of the guild. A member who types it goes into the hidden state of core (see STEALTH.md).

## Membership

A living is a guild member when its behavior list carries the entry `command.entered thievesguild ThievesGuildHide`. There is no separate
membership store and no join command (the owner asked for neither). A creator adds a member with:

```
behavior <player> add command.entered thievesguild ThievesGuildHide
```

and may pass a config, for example `{"verb":"lurk"}`. `behavior <player> remove ...` ends the membership. Someone without the entry who types `hide` gets core's
normal "Command not recognized": the module answers Allow and does not handle the line.

## The command

| Behavior type | Hook | Config | What it does |
|---|---|---|---|
| `ThievesGuildHide` | `command.entered` (required), applies to a living | `{ "verb": "hide" }` (`verb` defaults to `hide`; nothing else) | The line is exactly the verb (any case): the line is handled, the actor is told `You slip into the shadows.` and the module emits `living.conceal` for the actor named by the event (never a name from the line). Any other line, including `hide sword`, is answered Allow and not handled. |

Hiding while already hidden is handled with the same message: core's `living.conceal` is idempotent and the module keeps no state.
The message is the handled verdict's message, which core shows the actor, so the module needs no `emit:message.send` grant.

## Capability and the grants file

The module requests exactly one capability: `emit:living.conceal`. The owner adds it to `~/.config/mud/module-grants.yaml`:

```yaml
modules:
  thievesguild:
    - emit:living.conceal
```

(next to the entries of the other modules, as in MODULE_DESERT.md). Until it is there the module cannot hide anyone. It fails open (D60): at start it logs one line naming the
missing capability, and it answers Allow for every line, so `hide` is "Command not recognized". Core reads the grants file when a module connects, so restart the
module (or core) after changing it.

## What hide does and does not do

Does: puts the member into the hidden state; the others in the room no longer see or find them (STEALTH.md has the exact rule).
Does not: reveal anyone (core reveals on move and on say, tell and chat), keep any record of who is hidden, roll any skill or chance, or check the room.
See [STEALTH.md](STEALTH.md).
