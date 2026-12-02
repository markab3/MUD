# The thieves guild module

Project `MUD.Modules.ThievesGuild`, assembly name `thievesguild`, so it publishes as `modules/thievesguild/thievesguild` (D67). Built and published by
`scripts/deploy.sh` by convention; core starts it when `thievesguild` is in `ModuleHost:EnabledModules` (shipped value `desert,temple,thievesguild`).

Files: `ThievesGuildModule.cs` (wiring: name, the one capability, a log line at start if the grant is missing),
`Behaviors/ThievesGuildHideBehavior.cs` (the one behavior: class, catalogue metadata, handler). No state, no timers, no settings.

## Purpose

One command, `hide`, for members of the guild. A member who types it goes into the hidden state of core (see STEALTH.md).

## Membership

A living is a guild member when BOTH hold:

1. its guild (`Living.Guild`, see LIVING_STATS.md) is `Thieves Guild`, compared ignoring case (nothing else matches: not `Thieves`, not `Thieves Guild of the East`); and
2. its behavior list carries the entry `command.entered thievesguild ThievesGuildHide`.

The guild is what the module checks. Core sends it in the actor's snapshot as `components.guild` (a string, omitted when the living has no guild), so the module needs
no `read` grant. The entry is only the delivery mechanism: core hands a typed line to the behaviors on the actor and to nothing else, so without the entry the
module never sees the line. With the entry but another guild, or none, the module answers Allow and does not handle the line (core's normal "Command not recognized").

Making a member is therefore two steps (this is a known wart, see "Proposal" below):

1. set the player's guild to `Thieves Guild` on the website player edit page (admin only); and
2. add the entry: `behavior <player> add command.entered thievesguild ThievesGuildHide` (a creator command; a config such as `{"verb":"lurk"}` is allowed).

Removing the guild or the entry ends the membership. There is no join command in game (the owner asked for none).

**D57 and the snapshot.** D57 says snapshots carry core components only. The guild is a core component (it is a property of `Living`, not data owned by a module), so
adding it to the snapshot's `components` Struct next to `shortDescription` and `locationId` is within D57. It is an additive field of an existing free-form Struct:
no proto change and no contract version change (the strict-equality version in MODULES.md section 5 covers the Hello contract, which is untouched).

**Proposal, not built.** The second step could go away if core delivered a typed line to a module-declared verb (the module's manifest names `hide`, core offers the
line to that module with the actor's snapshot, and the module checks the guild). That is a change to core's `command.entered` delivery and the manifest, so it is a
separate card.

## The command

| Behavior type | Hook | Config | What it does |
|---|---|---|---|
| `ThievesGuildHide` | `command.entered` (required), applies to a living | `{ "verb": "hide" }` (`verb` defaults to `hide`; nothing else) | The actor is a member (guild `Thieves Guild`, any case, see Membership) and the line is exactly the verb (any case): the line is handled, the actor is told `You slip into the shadows.` and the module emits `living.conceal` for the actor named by the event (never a name from the line). Any other line, including `hide sword`, and any line from an actor whose guild is not `Thieves Guild`, is answered Allow and not handled. |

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
