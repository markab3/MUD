# Behavior catalogue (card t_76412a51)

A behavior entry on an entity is a `BehaviorRef` (hook, module, type, priority, config; `MUD.Core/Behaviors/BehaviorRef.cs`). The entity stores only
that reference; any (module, type) name is accepted when stored and one nothing provides is dormant (D10, D55, D60). Until this card nothing said
which behaviors exist or what their config keys mean: the knowledge was in code and in the module specs. The **catalogue** is that knowledge as data:
one metadata definition, written by whoever provides the behavior, shown on the website at `/creator/behaviors`, and designed so the next card (adding
and removing behaviors on things from the website) can render a form and validate a config from it.

This card is read-only. It adds no way to change a behavior on an entity. Editing came with card t_970c5e48 ("The editor", at the end of this file).

## The model: `BehaviorInfo` (`MUD.Core/Behaviors/Catalogue/BehaviorInfo.cs`)

One definition for every source (core code and modules). Authored by the provider:

| Field | Meaning |
|---|---|
| `module`, `type` | The name pair stored on entities. Letters, digits and punctuation, no spaces, at most 64 characters. |
| `title` | Display name, at most 80 characters. |
| `summary` | One line, at most 200 characters. |
| `description` | Plain paragraphs separated by newlines, at most 4000 characters. |
| `hooks` | The hooks it responds to (a subset of `BehaviorHooks.All`). Each: `hook`, `required` (true when the behavior only works if an entry is also attached under this hook; SecretExit needs `command.entered` for the verb and `heartbeat` to close), `note` (at most 300). |
| `appliesTo` | A subset of `room`, `item`, `feature`, `living`: what it can be attached to. |
| `config` | The settings, a list of fields (below). |
| `example` | A valid config as JSON text (an object, at most 4096 bytes). It must pass the schema above. |
| `notes` | Free text, at most 1000 characters (for example "also needs the component food.servings"). |
| `since` | Optional: the version it appeared in. |

A config field: `name`, `type`, `required`, `default` (JSON text, shown as is), `min` and `max` (integer fields only), `values` (string fields: the
allowed values, an enum), `description` (one line, at most 200).

**Field types**: `string` (JSON text), `integer` (a whole number, within min and max when given), `boolean`, `stringlist` (a list of text, for
example room keys), `json` (anything; no checks). A string field with `values` accepts only those.

Derived by core, never authored: `source` (`core`, `module:<name>` or `dormant`), `state` and usage (below).

**Checks** (`BehaviorSchema`): `StructureProblems` (names, lengths, known hooks and kinds, field types, no repeated names, min at most max,
min and max only on integers, values only on strings, defaults and example valid against their own field, no `<` or `>` in any text),
`CompletenessProblems` (what a core behavior must also have: title, summary, description, at least one hook, at least one kind, an example, a
description on every field) and `ConfigProblems(info, json, allowExtraKeys)` (a config against the schema: object, required keys present, types,
ranges, enum values, unknown keys refused unless `allowExtraKeys`). The editor card will call `ConfigProblems`.

## Source 1: behaviors built into core

`InProcessBehaviorRegistry` registers a handler with `Register(BehaviorInfo, IEventHandler)`. The (module, type) come from the info, and the
registration **throws** when the info is incomplete, so a core behavior cannot exist without metadata. The overload without metadata is `internal`
(tests of the dispatcher use it); production code in core uses `CreateShared`, which registers each behavior with the `Info()` its own class builds (see below).

**To add a core behavior** (one file; pick the subfolder of `MUD.Core/Behaviors` by what it attaches to: `Items/`, `Rooms/`, `Livings/`, `Features/` when the first one exists; never by hook, a behavior may use several): create `<Name>Behavior.cs` there, in the namespace `MUD.Core.Behaviors.<Folder>`. The file holds the handler class, `public static BehaviorInfo Info()` (title, summary, hooks, `appliesTo`, config fields, example, notes, and `SourceFile = SourcePaths.Capture()`), the `Module`/`Type` constants, and the behavior's own data: its component-name constant and, when it has one, its data class (as `BleedingStatus` sits beside `BleedingBehavior`). Then register the handler with its info in `CreateShared`. The next paragraph is what the tests then check.
`MUD.Tests/Behaviors/BehaviorCatalogueTests` checks, with no further work: every registered handler has an info, every info is
complete, every example passes its own schema, and the schema field names equal the config keys the class reads (the test reads the class source
and extracts the string literals of its config reads, so a key added in code and not in the schema, or the reverse, fails the build). A new class
that reads config in a way the test's patterns do not see needs its pattern added there.

Metadata exists for `status.Bleeding` and `secretexit.SecretExit`. Bleeding has no settings: its state is in the component `status.bleeding`, named in the
notes. (`food.Food` and `wand.Wand` were removed when Food and Wand became item types again, specs/ITEM_TEMPLATES.md "Usable items"; no core behavior
applies to items now, and the `item.used` hook is where an item behavior of a module or a creator answers a use.)

**Module commands are not in the catalogue.** A command a module declares (MODULES 5.4) is not a behavior: it has no entry on any entity and no config, so nothing is described here. The thievesguild module's `ThievesGuildHide`
behavior used to be listed in this catalogue; it was removed together with its class when `hide` became a learned command (MODULE_THIEVESGUILD.md), and the module now provides no behavior type.

## Source 2: modules (`--describe`)

The `--describe` document gains an **optional** array `behaviors`:

```json
{ "name": "temple", "version": "1.0.0", "contract_version": 1, "behavior_types": ["DesertTempleTrap", "TempleLeverRoom"], "required": false,
  "behaviors": [ { "type": "DesertTempleTrap", "title": "Temple trap", "summary": "...", "description": "p1\np2", "since": "1.0.0",
    "hooks": [ { "hook": "living.enter", "required": true, "note": "..." } ], "applies_to": ["room"],
    "config": [ { "name": "pit_room", "type": "string", "required": true, "default": null, "min": null, "max": null, "values": [], "description": "..." } ],
    "example": { "pit_room": "temple.pit" }, "notes": "..." } ] }
```

- `behavior_types` is unchanged and **still wins for the list of names**: an entry in `behaviors` for a type that is not listed is dropped with a log
  line; a listed type with no entry appears in the catalogue with its name only and the text "No description provided."
- **No contract version bump for this part.** (Module commands, MODULES 5.4, raised the number to 2 later; the describe document is still not part of it.) `ContractVersion` is the strict-equality number of the wire contract between core and a module (`Hello`, D24;
  MODULES section 5). The `--describe` document is not part of it: it is read by core's scan (D67), whose parser has always ignored properties it does
  not know and treats `arguments`, `behavior_types` and `required` as optional. Adding an optional property changes nothing an old module sends and
  nothing a new module's old counterpart reads, and the proto decisions so far (new optional fields, new RPCs) have been additive without a bump.
  A bump would refuse every module built before this card; it is reserved for a change that makes old and new unable to talk.
- **Old modules keep working.** A module that sends no `behaviors` is parsed exactly as before (test: `ADescriptionWithoutBehaviors...`).
- **Bad metadata never stops a module.** Each entry is judged alone. An entry that is not an object, has no type, has an unknown hook, kind or field
  type, a text over its limit, or an example that fails its own schema is skipped and one line is logged (`Module 'x': behavior metadata for 'T'
  ignored: ...`); the rest are kept. A `behaviors` that is not a list is ignored whole. At most 50 entries are read per module; `--describe` output
  is already limited to `DescribeMaxOutputCharacters` (64 KB by default). Markup characters are neutralised on the way in.
- Core keeps the parsed description per module in the supervisor (`ModuleStatus.Catalogue`): the **last successful describe**, kept while the module
  is stopped, failed or its folder is gone. A module never described has no catalogue (`null`): its behavior names are unknown and the page says so.

**To add a behavior in a module**: create `Behaviors/<Type>Behavior.cs` in the module project (one file per behavior type) holding a class that derives from `ModuleBehavior` (type name, hooks, `Metadata`, `HandleAsync`) and the state only that behavior owns; register it in the module class with `.Behavior(new <Type>Behavior(...))`. The file layout is in MODULE_SDK.md. **SDK**: `ModuleDefinition.Behavior(ModuleBehavior)` or the older `ModuleDefinition.Behavior(type, hooks, handler, BehaviorMetadata metadata = null)`, which keeps working. `BehaviorMetadata.For(title, summary)` is a fluent builder
(`Describe`, `Hook`, `AppliesTo`, `Text`, `Integer`, `Boolean`, `TextList`, `JsonValue`, `Example`, `WithNotes`, `SinceVersion`), declared next to the behavior;
`ModuleRunner.Describe` prints it. `MUD.Modules.Hello`, `Desert` and `Temple` carry real metadata (each in its own `Behaviors/<Type>Behavior.cs`): the hooks and config keys come from their code and
specs (MODULE_DESERT, MODULE_TEMPLE), defaults from the code. `BehaviorCatalogueTests` checks, for the three modules, that every type prints metadata
that core parses with no warning, is complete, validates its example, lists the hooks the module registered, and that the documented field names
equal the `call.Config` keys the module source reads.

## Source 3: dormant

Every (module, type) found stored on a room or an item template that neither core nor any module provides is listed under "Not provided (dormant)" with
its usage counts, so a typo (`SecrtExit`) or a removed module shows. A module that is only stopped still provides its types (its group shows the state
"Stopped"); they are not dormant. **Not scanned**: feature copies (a `Feature` in this repository carries no behavior list; if that changes, extend the
scan) and living entities (players and NPC copies are runtime state and not read here).

## State and usage

State per source: core is always `Available`; a module is `Running` (Connected or Ready), `Stopped` (started at least once since core started and now stopped),
`Not started` (stopped and never started in this run), `Folder missing`, or `Not available now` (starting, backoff, failed, refused, stopping; the Modules
page has the detail). Dormant entries are `Dormant`.

Usage per behavior is a scan of the stored rooms (`IRoomRepository.ListBehaviors`, only `_id` and `behaviors`) and item templates (`IItemTemplateRepository.List`):
the total of rooms and of item templates that carry the (module, type) under any hook, and the first 50 keys of each in ordinal order. If the scan
fails, `usage_unavailable` is set, every usage is empty and the page says so. The scan reads the whole room collection on each call; the page is a
creator tool, not a hot path. If that grows costly, cache or index it then.

## Admin API

`ListBehaviors(TokenRequest) returns (ListBehaviorsReply)`: creator or admin, read-only, no audit. See `specs/ADMIN_API.md` ("Behavior catalogue"). The
catalogue is small, so there is no paging and **no cap beyond the text limits above** (at most about 64 KB per module, a few dozen entries); every string
is length-capped and free of `<` and `>` (neutralised in the parser, capped again when the reply is built).

## Website

`/creator/behaviors` (`Behaviors.razor`, `BehaviorsPresenter.cs`), creator or admin, menu label "Behaviors" in the Creator section. See `specs/WEB.md`
("Behaviors page"). The room edit page and the item template edit page link each stored behavior to its entry (`/creator/behaviors#bh-<module>--<type>`) and
show "not in the catalogue (dormant)" when nothing provides it. If the catalogue cannot be read those pages show plain text and still work.

The banner "to add a behavior today use the `behavior` creator command; adding from the website is coming" is shown while the editor card has not merged
(`BehaviorsPresenter.ShowAddBanner`). On this branch the room page was still read-only and the item template page's raw behavior fields are the only
website editing, so the banner is on. The editor card flips it.

## What the editor card will use

- `BehaviorInfo.Hooks` (with `Required`) to offer the hook choices and to warn when a required hook is missing (SecretExit needs two entries).
- `AppliesTo` to offer only behaviors that fit the thing being edited.
- `Config` to render one input per field by type (text, whole number with min and max, checkbox, a list of lines, a JSON box), with the default as the
  placeholder, `values` as a native `<select>`, and `required` marks.
- `ExampleJson` to prefill a new entry.
- `BehaviorSchema.ConfigProblems(info, json, allowExtraKeys)` to validate before sending. The same code is in core, so core can validate again on write.

## Open questions for the editor card (answered below, "The editor")

1. **Which entity kinds first?** Rooms and item templates are the two the catalogue counts; living entities carry runtime state; features carry no list here.
2. **Priority.** `BehaviorRef.Priority` is stored and copied but core gives it no meaning (D7: handler order is not significant). Hide it, default 0, or show it?
3. **Strict or lenient config validation.** Refuse keys the schema does not name (`allowExtraKeys: false`), or allow them so a newer module's keys survive an older
   catalogue? Core behaviors read only the keys listed; a typo'd key is silently ignored at run time, which argues for strict.
4. **Removing a behavior that carries runtime state** (`food.servings`, `wand.charges`, `status.bleeding`). Removing the entry loses the verb but leaves the
   component. Should removal also remove it, ask, or only warn? Food and Wand add their component through code (`Attach`), not through the entry, so adding
   the entry alone gives an item that says "nothing left"; the editor may need to offer the initial component data (their `notes` say so).
5. **Dormant entries.** Allow adding one at all (D55 says any name is stored), or only from the catalogue?

## The editor (card t_970c5e48)

Behaviors are added, configured and removed on **rooms and item templates** from their edit pages (`BehaviorEditor.razor`, `specs/WEB.md` "Behaviors editor"), through `UpdateRoom` (`behaviors_set`) and the item template save (`specs/ADMIN_API.md` "Editing behaviors"). Core checks everything again in `BehaviorValidator`; the page's checks are only for what it can say better (JSON that does not parse). The five open questions were decided by default answers chosen by the concierge; the owner can change any of them later:

1. **Entity kinds: rooms and item templates only.** Living entities and features come later. A behavior is offered only on a kind listed in its `applies_to`; one with no `applies_to` is offered nowhere (catalogue only).
2. **Priority: hidden.** 0 for a new entry, kept as stored for an existing one (the editor never changes it).
3. **Config validation: strict** when the behavior is in the catalogue with metadata: unknown keys, wrong types, out-of-range, missing required keys, bad enum values, a hook the behavior does not declare and a kind it does not apply to are refused, naming the entry and field. A behavior the catalogue does not describe (dormant, unknown module, no metadata) can only be **kept** (sent back unchanged) or **removed**. An entry sent back exactly as stored is never re-checked.
4. **Removing is always allowed.** When the notes name a component the behavior manages (food.servings, wand.charges), the confirmation says the component data stays and is not deleted; the editor never deletes components. Item templates carry free component JSON, so adding Food or Wand offers one click that puts starting data (`servings` 1; `current`/`max` 3) into the component data text; rooms cannot carry components, so the row says to set the component another way after saving. (The starting values are in `BehaviorCatalogueView.ComponentStart`; the behaviors' own examples are empty because they have no settings.)
5. **Dormant entries cannot be added**; existing ones are listed with the "not in the catalogue (dormant)" label and can be removed (or kept).

Other rules: a `required` hook without its entry is a **warning** (SecretExit with only the heartbeat entry), shown after the save, never a refusal; the page offers the missing hook as a one-click button. A behavior of a stopped module can be added (state badge and a hint). The in-game `behavior` command's add path is unchanged (it does not use the validator: it has no catalogue seam and adding one is a separate change). The "adding is coming" banner on the Behaviors page is off. Not covered: feature copies and living entities (still read-only or in-game), a real stopped module, and Mongo (see the PR).

## Source file, module grouping and the working filter (card t_30857e54)

**Source file.** `BehaviorInfo.SourceFile` (`source_file` in `--describe`, field 16 of `BehaviorEntry` in `admin.proto`) is the file that declares the behavior, relative to the repository root with `/` separators (for example `MUD.Core/Behaviors/Rooms/SecretExitBehavior.cs`, `MUD.Modules.Desert/Behaviors/DesertStormRoomBehavior.cs`). It is optional and additive: an older module or core without it leaves it empty and the page says "path not provided"; a dormant entry has none and shows none. Nothing is typed by hand:
- One helper, `MUD.Contracts/SourcePaths.cs`: `Capture([CallerFilePath])` and `Relative(absolutePath)`. The compiler records the absolute path of the build machine, in its style (Windows `C:\src\MUD\MUD.Core\X.cs` or Linux `/home/a/MUD/.worktrees/t/MUD.Core/X.cs`); `Relative` turns both into `MUD.Core/X.cs` by keeping everything from the last project folder (a folder starting `MUD.`, never the file name) onward, and gives an empty string, never a guess, when there is none. `IsSafeRelative` is what core applies to a module's reported path (plain characters, no `..`, not rooted, at most 200 characters; anything else is dropped and the entry stays).
- Core behaviors: each class carries `public static BehaviorInfo Info()` (`SecretExitBehavior`, `BleedingBehavior`) which builds the whole entry, text included, and sets `SourceFile = SourcePaths.Capture()`, so the path is the implementing class's own file. `InProcessBehaviorRegistry.CreateShared` registers `X.Info()`. (The text used to sit in a `CoreBehaviorCatalogue` class apart from the behaviors; it moved into each behavior's file so one visit shows the whole behavior, and `CoreBehaviorCatalogue` is gone.)
- Modules: a `ModuleBehavior` (one file per behavior type in the module's `Behaviors/` folder) captures the file of its own class at build time (see MODULE_SDK.md); `ModuleDefinition.Behavior(type, hooks, handler, ...)` still captures its caller's file with a trailing optional `[CallerFilePath] string sourceFile` and stores `SourcePaths.Relative(...)`. `ModuleRunner.Describe` prints it as `source_file`. Hello, Desert and Temple use `ModuleBehavior`, so `source_file` is the behavior's own file (for example `MUD.Modules.Temple/Behaviors/TempleTrapBehavior.cs`).
- Page: the expanded entry shows `File: <path>`. The summary row also shows it as a muted one-line `.mud-bh-path` only when it has at most 34 characters (`BehaviorsPresenter.SummaryPathMaxChars`; the usable width of the column at 360px is about 270px and the muted line is about 7.7px per character); the line is `nowrap` and clipped as a second guard. Today every core path (35 to 42 characters, for example `MUD.Core/Behaviors/Items/FoodBehavior.cs` is 41) is shown when expanded only; the module paths are longer still (`MUD.Modules.Hello/Behaviors/HelloGreeterBehavior.cs` is 51), so they are shown expanded too.

**Grouping.** The page groups by module as the primary grouping: "Core" first (all core behaviors in one group, listed by module then type, each still showing its own `module.Type`, so `status.Bleeding`, `food.Food`, `secretexit.SecretExit`, `wand.Wand` stay visible), then one group per module sorted by module name, then "Not provided (dormant)" last. Inside a module group entries are sorted by title. Each group is a collapsible `<details class="mud-collapse mud-itemgroup mud-bh-group">`, open by default, arrow at the left, the state badge after the name and the entry count at the right end.

**The filter did nothing (cause).** `LiveFilter` runs the page's `Apply` callback, which returns an action that publishes the text into the page's own state (`presenter.Filter = text`). The runner executed that action through the filter component's own `InvokeAsync`, and `InvokeAsync(work)` only runs code on the render thread; it does not render. Only `LiveFilter` itself was redrawn (its status text), so the parent page, which owns the list, kept the old markup. Measured in the browser before the fix: Behaviors and the item template list showed no change; the players and terrain filters already worked because their publish also calls `NavigateTo`, whose location change re-renders the page (they now bind `Applied` too, so they no longer depend on that). Fix: `LiveFilter` has an `EventCallback Applied` parameter, raised after the publish action; every page binds it (`Applied="@(() => { })"`), and an `EventCallback` renders the component that owns it, which is the page. A test (`LiveFilterRerenderTests`) drives the real component and fails without the binding, and another test fails for a `<LiveFilter` without `Applied`.
