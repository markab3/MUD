# Planar Realms — Specs

Initial draft generated 2026-09-21 from a full codebase analysis (base
commit `ce8f7b9`).

| File | Contents |
|---|---|
| [BRANCHING_POLICY.md](BRANCHING_POLICY.md) | **Mandatory** branch rule: all changes on non-master branches; never commit or push to master; enforcement via CI/CD + contributor guidelines |
| [DESIGN_PRINCIPLES.md](DESIGN_PRINCIPLES.md) | Standing design intent: total persistence, definition vs state, string ids, YAML content pipeline, branch and commit conventions, no helper grab bags |
| [SPEC.md](SPEC.md) | Project purpose, scope, tech stack, known issues, open questions |
| [ARCHITECTURE.md](ARCHITECTURE.md) | Module layout, dependency graph, boot sequence, DI, game loop, data flow, domain model, persistence |
| [PROJECT_LAYOUT.md](PROJECT_LAYOUT.md) | **Current** project and folder map: every project and what references what, folder-by-folder tables for MUD.Core, MUD.Data, MUD.Web, the SDK and modules (what belongs, what does not), scripts, contracts, specs, content, tests, and "adding a new ..." lists. Checked by `MUD.Tests/ProjectLayoutTests.cs` |
| [API.md](API.md) | Key interfaces: ICommand, telnet Server/Client, IRepository, ITerminalHandler, entity extension points, World |
| [CONFIGURATION.md](CONFIGURATION.md) | Runtime config (environment, appsettings), build, local dev |
| [DEPLOYMENT.md](DEPLOYMENT.md) | systemd user unit, `scripts/deploy.sh`, rollback, triggering deploys |
| [WEB.md](WEB.md) | MUD.Web site: config, routes, cookie auth model, plaintext password caveat |
| [WEB_BLAZOR.md](WEB_BLAZOR.md) | **Built (cutover done):** the Blazor Server + Fluent UI site that replaced the Razor Pages: components per page, auth/circuit flow, mobile-first layout, reconnect strategy, tests, CI/deploy impact, migration and rollback, open questions |
| [ROOM_FILES.md](ROOM_FILES.md) | Area YAML format and import semantics. **Partly superseded by V2 (D39)**: sections 4.5, 6, 7, 9 obsolete; YAML is an optional one-off import/export format |
| [ITEM_TEMPLATES.md](ITEM_TEMPLATES.md) | Item templates: Mongo library of reusable item definitions keyed `<area>.<local>`, rules, version, relation to areas, open questions |
| [TERRAIN_GENERATORS.md](TERRAIN_GENERATORS.md) | Terrain generators for ASCII maps (draft): `ITerrainGenerator` classes, Mongo-backed library seeded from YAML, neighbour-aware text, `x-gen` provenance, regen/update/map re-import semantics, admin gRPC surface and web pages, open questions |
| [WEB_EDITING.md](WEB_EDITING.md) | Web editing vs the live game: allow-lists, roles, audit. **Rev/poll parts removed in P6-5 (D30)** |
| [ARCHITECTURE_V2.md](ARCHITECTURE_V2.md) | V2 redesign revised to the owner's decisions D1..D39: core / front-end split, composition via entity behavior lists, process-per-module over gRPC on Unix sockets. Current-state inventory, target architecture, entity and behavior model, phase summary |
| [LIVING_STATS.md](LIVING_STATS.md) | Living vitals (Health, Stamina, Alacrity), experience and six ability scores: ranges, defaults, clamping, persistence; "Vitals and conditions" (death, exhausted, stunned, unconscious) as intended meanings, **not implemented yet** |
| [SPELLS.md](SPELLS.md) | The spell framework (built, no spell yet): the `Spell` base class and its alacrity cost curve and clamp, the code-defined `SpellLibrary`, `cast` and `spells`, steps with caster and room messages, interruption by moving or holding, material components, `KnownSpells`, `teach`, books and `read`, NPC templates with spells |
| [STEALTH.md](STEALTH.md) | The hidden state of a living: runtime flag, who can see a hidden living, reveal on move or talk, the `living.conceal` module action; what it does not do |
| [BANKS.md](BANKS.md) | A room that is a bank (`BankRoom`): the vault, per-room balances, the `deposit`, `withdraw` and `balance` commands, the area file `type: bank`, admin API and website |
| [SHOPS.md](SHOPS.md) | Gold, item value, a room that is a shop with real stock, the `list`, `buy`, `sell` and `value` commands, the area file `shop` key, admin API and website fields |
| [COMBAT.md](COMBAT.md) | Combat: the `attack` command, runtime-only fights, the round every third heartbeat, the `yield` command, how a fight ends; **combat resolution (built, R1 to R10):** the attack roll with skill offence and stance defence, the `stance` command, shield scaling, armor as a percent save, per-weapon miss line and penetration, innate weapons, the offhand attack; open points R12 |
| [CORE_API.md](CORE_API.md) | V2: event model (Before/After, Allow/Deny with emitted events), front-end-neutral core API, module calls, gRPC over two UDS sockets (message sketches, .NET 8 notes), and "Gaps found while revising" (G1..G31) for the owner |
| [MODULES.md](MODULES.md) | V2: manifest, launch entries and grants, lifecycle, supervision, dormant behaviors, worked examples A (desert sandstorm) and B (temple lever and traps), failure modes, testing |
| [V2_PHASES.md](V2_PHASES.md) | V2 phase plan: the seven phases, the pre-phase-4 spike, deliverables, risks, sizes and the proposed card split (phase 1 in implementable detail) |
| [OPEN_QUESTIONS_V2.md](OPEN_QUESTIONS_V2.md) | V2 decisions record: D1..D39 with pointers to the implementing sections, and "Still open or deferred" (name kept for link stability) |
| [V2_SPIKE_RESULTS.md](V2_SPIKE_RESULTS.md) | Throwaway spike results (D38): gRPC over Unix domain sockets, Kestrel on two UDS endpoints, Grpc.Tools codegen, round-trip latency, process supervision |

Convention: these are lightweight living documents — update the relevant
file when the behavior they describe changes.
