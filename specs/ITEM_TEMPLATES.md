# Item templates

Cards t_ae0cd319 (library, admin rpcs, website pages) and t_0c2a2723 (references: search rewards, `clone`, delete protection, stale report). Status: built.

Owner request: "Maintain a library of item templates that I can reference. These should be organised by area." The decisions below were made by the
concierge, not the owner; the owner can change any of them.

## Entity

An item template is a Mongo document (collection `item_template`) holding the authored definition of an item. It is not an item: it is not loaded
into the game, no `InventoryItem` is created from it, and the inventory runtime classes are unchanged.

| field | rule |
|---|---|
| `id` (`_id`) | `<area>.<local>`, like a room key: area prefix grammar (`RoomRules.CheckAreaPrefix`), a dot, a local key `^[a-z0-9_]+$`; at most `RoomRules.MaxKey` characters; unique; never changes |
| `area` | must equal the id's prefix and have an area record |
| `short`, `long` | the room rules (`RoomRules.CheckShort`, `CheckLong`): short one line up to 100, long up to 4000 |
| `handles`, `adjectives`, `plurals` | lists of words, null-safe (null = empty, never a NullReference; see the Plurals bug fixed in PR 109), at most 32 entries, entry at most 64 characters, no repeats |
| `components` | optional free JSON object, at most `BehaviorRef.MaxConfigBytes` (4096) BSON bytes; stored as a document |
| `behaviors` | optional list, the `BehaviorRef` shape: `hook`, `module`, `type`, `priority`, `config` (+ `schemaVersion`), at most 20, each validated by `BehaviorRef.Validate`; not checked against the running modules |
| `weight`, `hands`, `wearable`, `slots` | the item properties below; each omitted from the stored document when it has its default |
| `value` | whole gold, 0 or more, default 0 (specs/SHOPS.md); stored as `value`, omitted when 0, on every kind; copied to an item made from the template |
| `version` | integer, 1 on create, +1 on every update that changes a field; so a later copy of a template can be recognised as stale |

Field names and words in this document follow `InventoryItem` / `GameObject` (short, long, handles, adjectives, plurals, components, behaviors).

## Item properties (weight, hands, wearable, slots)

Owner request 2026-11-30 (wearing, wielding, weight). Card 1 of 3 built the fields only; the equipment rules and commands are card 2, the
website fields card 3. The decisions are the concierge's reading; the owner can change any.

- One value type, `ItemProperties` (MUD.Core/GameObjects), holds the four fields and their rules. `InventoryItem` and `ItemTemplate` each
  expose it as `Properties` and store the four fields flat (`weight`, `hands`, `wearable`, `slots`); the area file reward definition carries
  the same keys. Validation is `ItemProperties.Check()`; `ItemTemplateRules.CheckProperties` calls it.
- `weight`: units of 0.1 oz, so `40` = 4 oz (`short`, 0..32767, default 0, never negative). Carried weight is the sum over carried, held and
  worn items; the maximum is 40 lb = 6400 (card 2, applies to `get` only).
- `hands`: 0 = cannot be wielded, 1 = one-handed, 2 = two-handed (occupies both hands).
- `wearable`: whether the item can be worn. `slots`: names of the body slots a worn item covers, only meaningful when wearable. A wearable
  item with no slots is allowed and occupies nothing (a necklace). Slots on an item that is not wearable are **cleared on save** (not an error;
  not stored, not copied by `ToItem`).
- A slot name is lower-case letters with single spaces or underscores between words (`torso armor`, `hands_armor`), at most 30 characters, at most
  8 slots, no duplicates. Slot names are free text, not a fixed list ('torso' and 'torso armor' are different slots); comparison is exact.
- Defaults are not stored, so existing documents load as 0 / 0 / false / none and the stored shape of an item with defaults is unchanged.
- `ToItem()` (the importer's reward copy and `clone`) copies the four fields; a later change to the template does not change the copy.
  `templateVersion` comparison is unchanged.
- **Admin API and website (card 3).** `ItemTemplateRecord` carries `weight`, `hands`, `wearable` and `slots` (`specs/ADMIN_API.md` "Item
  templates"); the item template edit page has a collapsible Equipment section and the list shows a muted line for a template that has any
  of them (`specs/WEB_BLAZOR.md` Appendix G).

### Armor, covered body parts and wound bands (combat card 3, specs/WOUNDS.md 7.3)

`ItemProperties` also holds `Armor` (a whole number, 0 or more), `Covers` (body part names, see `BodyPart` in MUD.Core/Fighting) and
`WoundBands` (a list of `{ part, from, to, wound }`). `InventoryItem` and `ItemTemplate` store them flat as `armor`, `covers` and `woundBands`,
each left out when default, so stored documents without them load as 0 / none / none.

- `armor` and `covers` follow `slots`: they are only meaningful when the item is wearable and are **cleared on save** (not an error, not
  stored, not copied by `ToItem`) when it is not. `woundBands` are stored whether or not the item is wearable (a weapon need not be worn).
- Covers are separate from slots; slots stay as they were (wear conflicts only).
- Rules (`ItemProperties.Check`): armor 0 or more; each cover is one of the eight names (`head`, `neck`, `torso`, `left arm`, `right arm`,
  `hands`, `legs`, `feet`), no repeats; each band names a body part or `any`, has `from` and `to` in 0..100 with `from` not above `to`.
  Bands may overlap and nothing limits their number; the first matching band in list order wins. The wound type id is **not** checked
  when stored: an unknown id is looked up when the item is attacked with, and then inflicts nothing.
- **Meaning of `armor` (combat resolution, specs/COMBAT.md R4).** `armor` is the percent chance that the worn item saves a blow that would wound, reduced by the weapon's penetration (floor 0, ceiling 95); it was a number subtracted from the roll before. No stored value changed.
- **`missLine`, `penetration`, `scaling` (specs/COMBAT.md R5, R8).** `ItemProperties` also holds `MissLine` (0 to 100, default 30) and `Penetration` (0 or more, default 0), owned by a Weapon, and `Scaling` (0 or more, default 100, a percent), owned by a Shield; a kind that does not own a field clears it on save. Stored flat on items and templates, omitted when the default. Admin API: `ItemTemplateRecord` `miss_line = 26` (optional), `penetration = 27`, `scaling = 28` (optional) with `INVALID` field errors `MissLine`, `Penetration`, `Scaling`; the update audit lists them. Website: `#it-miss-line` and `#it-penetration` in the Weapon wounds section, a Shield section with `#it-scaling`, and the Armor field labelled "Armor (percent chance to save)".
- **Area-file keys.** `missLine` and `penetration` (weapon reward) and `scaling` (shield reward) are integers; a given key wins over the template's, a key for another kind is a validation error, and the exporter writes them only when not the default. Armor, covers and bands are still not keys of a search reward in a room file; they reach an item through an item template (`template:` rewards copy them) or the admin API. The area file exporter does not write them.
- **No creator `edit` path.** `MUD.Core/Commands/Creator/EditCommand.cs` exists but is an empty file, so no creator command sets item
  properties today; the fields are settable through the admin API (`ItemTemplateRecord`, specs/ADMIN_API.md) only, and by the website (card 6): the item template edit page has a collapsible Armor section (armor kind only: an armor value and one checkbox per body part for covers) and a collapsible Weapon wounds section (weapon kind only: handling and damage selects and a list of bands, each row a body part select with `any` and the eight parts, a first and last roll 0..100 and a wound type select from the wound library, with Add wound band and Remove band buttons). The page applies the rules above before sending and shows the sentences inline (specs/WEB_BLAZOR.md "Item template pages").

> **Revised 2026-12-15 (specs/ITEM_KINDS.md, specified, not yet built):** capabilities are interfaces (`IHoldable`, `IWearable`, `IContainer`, `IUsable`), not base classes; the class `Holdable` and the kind word `holdable` go; new concrete classes `Torch`, `Pouch`, `Knapsack` with the kind words `torch`, `pouch`, `knapsack`; a container kind needs a `capacity` (weight units) on its template; a container's weight is its own plus its contents'. Where the paragraph below names `Holdable`, read the revision.
>
> **Built (specs/ITEM_KINDS.md):** dedicated item kinds Holdable (Weapon, Shield, Wand), Armor, Clothing and Food; the template
> field `usable` became the general `kind`; `ItemKindMigration` converted stored items and templates from the flags below (it has run and was deleted by card t_9e909f59). A plain item owns none of hands, wearable, slots, armor, covers or woundBands any more; the kind that owns a field stores it.

## Usable items (Food and Wand)

Owner direction 2026-12-03 (card 4 of 4 of the commands series): "Wand and food probably should go back to core as types with a behavior spot for
their effects." They had been item subclasses, were turned into attachable behaviors (commit 7bc79b5, "Turn Food and Wand into attachable item
behaviors ... remove the Food and Wand subclasses and their dead registrations": the subclasses were not registered for DI and could not be stored),
and are now item types again, this time stored and registered. The decisions below are the card's reading; the owner can change any.

- **Type.** `UsableItem` (MUD.Core/GameObjects) is an abstract `InventoryItem` with `Uses` (left), `MaxUses`, the verb, the text of an empty one
  (`EmptyText()`) and what happens when the uses run out (`RunOut(user)`). `Food` (verb `eat`) and `Wand` (verbs `zap`, `use`) are its two subclasses:
  Food is removed from its holder after the last serving ("You finish the X."); a Wand stays and fizzles. Stored flat as `uses` and `maxUses` on the item
  document with the class discriminator (`_t`) naming `Food` or `Wand` (the same way a stored `Player` or `NPC` is told apart); an ordinary item has none
  of the three, so stored ordinary items are unchanged.
- **Commands.** `eat <item>` is `EatCommand` in `Commands/Living`, a default command. `zap <item>` / `use <item>` is NOT a registered command: a `Wand` supplies it
  (`Wand.SuppliedCommand()` returns a `WandCommand` built from that wand) to any living that has the wand on their person (carried, held or worn). `Living.ResolveCommand`
  reads those commands in a step after the room's commands and before the known commands (`Living.GetItemCommandSource()`), built each time from what is on the
  person now, so dropping the wand takes the verb away at once. It is in no command set (`AllCommands`, `DefaultCommands`, ...), never taught, and a living with no
  wand, a wizard included, gets "Command not recognized." for it. `commands` lists it under "Item Commands:" as "zap, use (from the wand of X)"; `help zap` works
  while a wand is held. The commands page and the ListCommands API are about registered commands and do not show it. Food supplies no command. Each command looks for the first
  item of its type among everything on the person (carried, held, worn) that matches the noun; no noun asks "Eat what? Syntax: eat <object>" /
  "Use what? Syntax: zap <object>" (also with exactly one wand held); two wands answer to the name typed, the first match winning; nothing matching of that type answers "You aren't carrying any X to eat." / "... to zap."; an item with no uses left
  answers "There is nothing left of the X." / "The X fizzles; it has no charges left."; otherwise one use is spent and the messages are the ones the
  behaviors gave ("You eat some of the X." with "A eats some of the X." to the room, "You finish the X." and a player save after the last serving; "You zap
  the X. Nothing happens."). The grammar is unchanged: no target.
- **Effect spot: `item.used`.** After a use is spent core raises one After event `item.used` (hook `item.used`, in `BehaviorHooks.All`). Parties: `item` and
  `actor`, each with the hook `item.used`, so a behavior entry on the item or on the actor is delivered it. Payload: `actor` (id), `item` (id),
  `uses_left` (int, 0 after the last use). The built-in Food and Wand do nothing beyond the messages; the effect (heal, message, anything) is a behavior
  on the hook, from a creator (item template behaviors) or a module. The use is spent whatever the effect does, and a failing effect costs the use.
  It is not raised for an empty item, for no noun or for no match.
- **Template fields.** `kind` (since specs/ITEM_KINDS.md; it was `usable`: `"food"`, `"wand"`, now also the other kinds, absent = plain), `uses`, `maxUses` (not stored when 0, never negative, `uses` not above
  `maxUses`; not looked at, not stored and not copied for an ordinary template). `ToItem()` and a search reward copied from a template make a `Food` or
  `Wand` with the same uses; the area-file reward definition carries the three through the import (they are not keys of the file form).
- **Admin API.** `ItemTemplateRecord` carries `kind` (23; the old `usable` = 15 is removed and reserved), `uses` (int32 = 16) and `max_uses` (int32 = 17), additive (specs/ADMIN_API.md). A
  bad type or number is `INVALID`, field `Usable`. The audit lists `usable`, `uses` and `maxUses` as fields like the equipment ones.
- **Website.** The item template edit page has a Kind section whose uses fields show for Food and Wand (specs/WEB_BLAZOR.md "Item template pages").
- **Migration (one-time, to be deleted).** `UsableItemMigration` (MUD.Core/Repositories), run at start-up by MUD.Main right after
  `ThievesGuildHideMigration`: stored items (players: carried, held, worn; rooms: floor items and search rewards) and item templates that carry the
  component `food.servings` or `wand.charges` or the entry `food/Food` or `wand/Wand` become Food or Wand (the same uses; Food gets `maxUses` equal to its
  servings, a missing component is 0), and the component and the entry are removed. Idempotent. The behaviors `food.Food` and `wand.Wand`, their classes
  and their catalogue entries are removed.
- **Modules shipping their own item templates** is not part of this card.

## Relation to areas

The area is the key prefix, exactly as for rooms, so templates are organised by area without a separate grouping field: the list groups by `area`, and a
new template picks its area from the area dropdown (`ListAreas`) and types only the local key. Creating a template whose area has no record is refused
(`INVALID`, field `Area`), the same backstop as `CreateRoom`. Maps are not areas (the generator's map names are separate).

## Rules in short

- Admin rpcs (`ListItemTemplates` with an optional area filter, `Get`, `Create`, `Update`, `Delete`) for a creator or admin, audited first; see
  specs/ADMIN_API.md "Item templates". The website is `/creator/items` and `/creator/items/edit`; see specs/WEB.md "Item templates pages".
- Nothing is seeded automatically, except the weapon templates below.
- No new behaviors, and no new command classes: `clone` (below) is the existing stub; `proto` is still an empty stub.

## References (card t_0c2a2723)

"Reference" means content and creators point at a template by id instead of repeating the item definition. The decision (the concierge's, the
owner can change it) is **copy, not live link**: whatever refers to a template gets a copy of its fields, so gameplay never depends on a lookup.

- **Search rewards in area files.** `reward: {template: <area>.<local>, short?, long?}`. The importer copies the template's current fields,
  components and behaviors into the stored reward and records `templateId` and `templateVersion` on it. Unknown template = a phase 1 validation
  error naming the id. Full rules: specs/ROOM_FILES.md section 4.5 "Reward from an item template". Stored on `search.entries[].reward` as
  `templateId` / `templateVersion` (the `InventoryItem` fields of the same names; absent for an inline reward).
- **`clone <area>.<local>`** and **`clone item <area>.<local>`** (creator command, the existing `CloneCommand`; `clone npc <id>` and the rules for an id that
  is in both libraries are in `specs/NPC_TEMPLATES.md` "Spawning"): puts a new item copied from the template into the creator's
  inventory (short, long, handles, adjectives, plurals, components and behaviors) and saves the player. An unknown id answers `No such item
  template.` for `clone item <id>` (`No such item or NPC template.` for a bare id); a non-creator is refused as before; no id gives the syntax line. The clone records no `templateId`: it is a loose item, not a
  tracked reference. The command reads the libraries through lookup functions (`Func<string, ItemTemplate>`, `Func<string, NpcTemplate>`): the public constructor
  takes `IItemTemplateRepository` and `INpcTemplateRepository` (World's DI scan supplies it, as for `import`), an `internal` constructor takes the function
  directly (the seam of `regen` / `update`), so tests need no Mongo. Core could read the Mongo library from a command cleanly this way; no
  other seam was needed.
- **Referenced by.** The references are the stored search rewards that carry the template's id. `DeleteItemTemplate` is refused (`REFUSED`,
  "This item template is still used by N search rewards. Nothing was changed.") while any exists; the count comes from a scan of the rooms'
  `search.entries[].reward.templateId` (`IRoomRepository.WithTemplateReward`, read by `ItemTemplateReferences.Scan`). If the rooms cannot be
  read the delete answers `FAILED` (an unknown count is not "none"). The only reference kind that exists is the search reward; "other stored
  references" do not exist yet, and a new kind must be added to the scan.
- **Stale report.** `UpdateItemTemplate` bumps the version as before. `ListItemTemplateReferences` returns each copy with the version it holds
  and `stale` (its version is lower than the template's current one; a reward with no version counts as 0). The template edit page shows it
  read-only in a "Used by" section (rooms linked to their edit page).
- **Out of scope: refreshing.** Nothing re-copies a template into existing rewards. The only way today is to re-import the area file (which
  takes the template as it is). An `update`-style refresh of stale copies (like `update` for generated features) is a separate card
  (filed as a backlog card, see the card's report).

## Weapon templates

Owner request 2026-12-12: basic weapon templates in the default area, one for each combination of a weapon shape and a damage skill (the
eight combat skills of specs/SKILLS.md). The decisions are the card's reading (t_3bbed7c8); the owner can change any.

- **Repo data.** `MUD.Core/ItemTemplates/weapon-templates.json` (embedded, stored shape, section `itemTemplates`). `WeaponTemplateSeeder`
  (MUD.Core/ItemTemplates) inserts each template with the stamp `startup`, logs one line per template, and runs in `World.PrepareDefaultArea`
  right after the default area record is ensured.
- **Seed once per id.** An existing template is never overwritten, and a template that was seeded once is never seeded again, so one the owner
  deletes stays deleted. The seeded ids are remembered in the document `weapon_templates` (field `seeded`, a list of ids) of the library meta
  collection (`terrain_meta`, next to the document `library`). A template that existed before the first run is left alone and counts as seeded.
- **Damage and shape.** Each template has `kind: weapon` and the real field `damage` (`piercing`, `slashing`, `cleaving`, `blunt`), a stored skill key (specs/ITEM_KINDS.md). Revision 2026-12-17 (card t_174f45a7): the field `handling` is gone (its small and one-handed values both became hands 1, two-handed hands 2, polearm hands 2 with `polearm: true`). The four small weapons and the four one-handed weapons are now eight one-handed weapons; the style is not on the weapon (specs/SKILLS.md 3.7). The old `components.weaponSkills` placeholder was removed by `ItemKindMigration`.
- **Hands.** The eight one-handed weapons 1; the four two-handed and the four polearms 2 (a polearm is held in both hands). Not wearable.
- **Wounds (combat resolution, specs/COMBAT.md R6).** Every template carries the row of its damage type: the same miss line, penetration and bands for light and heavy weapons alike (a heavier weapon does not differ yet). The bands are part `any`. Slashing and cleaving have four bands, blunt and piercing three; piercing leaves the net rolls from its miss line to its first band as glancing blows (no wound). The seeder never overwrites an existing template, so a live database keeps the templates it has until the owner decides a migration.

| id | shape / damage | hands | weight (0.1 oz) | miss line / penetration / bands (net roll -> wound) |
|---|---|---|---|---|
| `default.stiletto` | one-handed / piercing | 1 | 60 | 40 / 35 / 55-69 puncture, 70-89 deep_stab, 90-100 impalement |
| `default.hunting_knife` | one-handed / slashing | 1 | 100 | 25 / 10 / 25-54 scratch, 55-84 gash, 85-97 nasty_slash, 98-100 savage_slash |
| `default.cleaver` | one-handed / cleaving | 1 | 240 | 35 / 25 / 35-49 chip, 50-74 chop, 75-92 deep_chop, 93-100 cleave |
| `default.cosh` | one-handed / blunt | 1 | 120 | 15 / 15 / 15-59 bruise, 60-89 contusion, 90-100 crushed_ribs |
| `default.rapier` | one-handed / piercing | 1 | 320 | 40 / 35 / 55-69 puncture, 70-89 deep_stab, 90-100 impalement |
| `default.sabre` | one-handed / slashing | 1 | 400 | 25 / 10 / 25-54 scratch, 55-84 gash, 85-97 nasty_slash, 98-100 savage_slash |
| `default.bearded_axe` | one-handed / cleaving | 1 | 480 | 35 / 25 / 35-49 chip, 50-74 chop, 75-92 deep_chop, 93-100 cleave |
| `default.mace` | one-handed / blunt | 1 | 560 | 15 / 15 / 15-59 bruise, 60-89 contusion, 90-100 crushed_ribs |
| `default.estoc` | two-handed / piercing | 2 | 560 | 40 / 35 / 55-69 puncture, 70-89 deep_stab, 90-100 impalement |
| `default.greatsword` | two-handed / slashing | 2 | 800 | 25 / 10 / 25-54 scratch, 55-84 gash, 85-97 nasty_slash, 98-100 savage_slash |
| `default.great_axe` | two-handed / cleaving | 2 | 1120 | 35 / 25 / 35-49 chip, 50-74 chop, 75-92 deep_chop, 93-100 cleave |
| `default.maul` | two-handed / blunt | 2 | 1600 | 15 / 15 / 15-59 bruise, 60-89 contusion, 90-100 crushed_ribs |
| `default.spear` | polearm (polearm true) / piercing | 2 | 640 | 40 / 35 / 55-69 puncture, 70-89 deep_stab, 90-100 impalement |
| `default.glaive` | polearm (polearm true) / slashing | 2 | 960 | 25 / 10 / 25-54 scratch, 55-84 gash, 85-97 nasty_slash, 98-100 savage_slash |
| `default.lochaber_axe` | polearm (polearm true) / cleaving | 2 | 1120 | 35 / 25 / 35-49 chip, 50-74 chop, 75-92 deep_chop, 93-100 cleave |
| `default.polehammer` | polearm (polearm true) / blunt | 2 | 1200 | 15 / 15 / 15-59 bruise, 60-89 contusion, 90-100 crushed_ribs |

Not verified: the live database (the Mongo repositories were not run; the tests use in-memory fakes). The owner sees the templates on the item
templates page after the next deploy.

## Open questions

1. **Other references.** Features of area files, room items and shop stock still embed full definitions; only the search reward can point at a
   template. A feature `template:` would need a shape decision (features are not items).
2. **`proto`.** Should it save an item as a template? Left as a stub.
3. **Deleting an area with templates.** `DeleteArea` counts only rooms, so an area can be deleted while it still has templates, leaving them in a
   group without an area record (the list still shows them, named by prefix). Should delete be refused like it is for rooms?
   `IItemTemplateRepository.CountInArea` exists for this.
4. **File form.** ROOM_FILES.md open question 5: should templates also be YAML files (import and export)? Not built.
5. **Component data schema.** It is free JSON today. Should the known component types be offered or checked?
6. **Moving a template to another area** means a new id (the id is the key); there is no move rpc, as the area is the prefix.
7. **Concurrent edits.** Last write wins; the version only increases. The website does not keep unsaved drafts for this page.

## Armor and shield templates

Owner request 2026-12-21 (card t_e6c7e9ad): basic armor and shield templates in the default area. All values are **chosen**; the owner can change any.

- **Repo data and seeding.** `MUD.Core/ItemTemplates/armor-templates.json` (embedded, same stored shape). `ArmorTemplateSeeder` seeds it exactly as `WeaponTemplateSeeder` does the weapons (shared code: once per id, never overwrites, a deleted template stays deleted), with its own document `armor_templates` (field `seeded`) in the library meta collection, and runs in `World.PrepareDefaultArea` right after the weapons. `value` was added by the store card (section "Item values").
- **Armor** (`kind: armor`, wearable). `armor` is the save percent (specs/COMBAT.md R4); save chance = armor - penetration (R6: blunt 15, slashing 10, cleaving 25, piercing 35). Light 30 (saves 15 blunt, 20 slashing, 5 cleaving, 0 piercing), medium 50 (35, 40, 25, 15), heavy 70 (55, 60, 45, 35). Slot names are `<part> armor`.
- **Shields** (`kind: shield`, hands 1, not wearable) with the scaling percents of COMBAT.md R3: wooden 80, large wooden 100 (the default, not stored), steel tower 120.

| id | weight (0.1 oz) | slot | covers | armor / scaling |
|---|---|---|---|---|
| `default.leather_cap` | 40 | head armor | head | 30 |
| `default.leather_jerkin` | 300 | torso armor | torso | 30 |
| `default.leather_bracers` | 80 | arms armor | left arm, right arm | 30 |
| `default.leather_gloves` | 30 | hands armor | hands | 30 |
| `default.leather_greaves` | 160 | legs armor | legs | 30 |
| `default.leather_boots` | 120 | feet armor | feet | 30 |
| `default.chain_shirt` | 1100 | torso armor | torso | 50 |
| `default.chain_coif` | 300 | head armor | head, neck | 50 |
| `default.steel_breastplate` | 1600 | torso armor | torso | 70 |
| `default.steel_helm` | 500 | head armor | head | 70 |
| `default.plate_greaves` | 900 | legs armor | legs | 70 |
| `default.wooden_shield` | 300 | | | scaling 80 |
| `default.large_wooden_shield` | 600 | | | scaling 100 |
| `default.steel_tower_shield` | 1400 | | | scaling 120 |

Together the armors cover all eight body parts (the gloves cover `hands`, the coif the `neck`). Chosen: leather gloves are added beyond the requested list so `hands` is covered; no clothing kind is used.

## Item values and the General Store (card t_f12f85f8)

Owner request 2026-12-21: a general store with a starting stock of one of each item template, and a city square south of the entry. All gold values and the room choices are **chosen**.

- **Rooms** (`MUD.Main/Content/default.yaml`). There is no `default.entry`: the start room is `default.hall` (`WorldSettings:StartRoomKey`), so the **City Square** (`default.city_square`, outside, with a night description, light default) is its **south** exit (way back north). The **General Store** (`default.general_store`, a shop at 100 percent sell and 50 percent buy) is the **east** exit of the square (way back west).
- **Starting stock**: one of each of the 33 item templates of the default area (16 weapons, 11 armors, 3 shields, and `default.bread`, `default.quarterstaff`, `default.red_robe`), applied once as in specs/SHOPS.md section 5. The last three existed only in the live database (made on the website); their stored shape is now in `MUD.Core/ItemTemplates/general-templates.json`, seeded once per id like the others (never overwriting, so the live ones are untouched).
- **Values** (gold), in the `value` field of the three seed files: stiletto 25, hunting knife 20, cleaver 30, cosh 15, rapier 150, sabre 120, bearded axe 100, mace 90, estoc 140, greatsword 400, great axe 350, maul 300, spear 60, glaive 200, lochaber axe 220, polehammer 250; leather cap 15, jerkin 40, bracers 20, gloves 15, greaves 35, boots 25; chain shirt 250, coif 100; steel breastplate 400, helm 120; plate greaves 300; wooden shield 30, large wooden shield 60, steel tower shield 450; bread 3, quarterstaff 20, red robe 8.
- **One-time step** `DefaultItemValueMigration` (start-up, `MUD.Core/Repositories`): a stored default-area template that is in a seed file, has value 0 and version 1 (nobody edited it) gets the seed value; others are left alone; idempotent. To be deleted once it has run on the live database.
- **No NPC is placed** (the area file has no NPC placement).

## Coins template (card t_8d248a2b)

Kind `coins` (specs/ITEM_KINDS.md section 16) adds one field, `count` (a whole number, 1 or more, default 1), stored only for the kind. `MUD.Core/ItemTemplates/coin-templates.json` seeds `default.gold_coin` (count 1) once, with its own marker (`CoinTemplateSeeder`, marker document `coin_templates`). It is not in the General Store's stock list (a shop does not stock coins), so the store still holds one of each of the 33 other templates. The edit page shows a **Coins** section with the count (specs/WEB_BLAZOR.md item template pages: the kind select lists Coins).
