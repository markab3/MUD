# Writing a C# module: the SDK, the Hello module and the test harness (card P4-5)

Status: built in phase 4 card P4-5. Applies owner decisions D16 to D26, D40, D52, D57, D59, D61, D62, D65, D67, D69, D73, D74.
The protocol can be spoken without the SDK (the wire contract is language-neutral, D25); the SDK is a small convenience.

## Projects

| Project | What it is |
|---|---|
| `MUD.Modules.Sdk` | Library. `ModuleDefinition` (what a module declares), `ModuleBehavior` (one behavior type of a module), `ModuleRunner` (connection loop, Ping loop, one delivery at a time, verdicts, `--describe`), `ModuleContext` (named helper methods that call core, D40), `ModuleEvents` (builders for emitted event records), `Payloads` (generic map helpers). References `MUD.Contracts` and `Grpc.Net.Client`. |
| `MUD.Modules.Hello` | The trivial module. Assembly name `hello`, so it publishes as `modules/hello/hello` (D67). Layout: `HelloModule.cs` (wiring), `Behaviors/HelloGreeterBehavior.cs`. |
| `MUD.Tests/ModuleTestHarness.cs` | The test harness. Lives in `MUD.Tests` because it needs core internals. |

## A module in a screenful

```csharp
public static Task<int> Main(string[] args)
{
    ModuleDefinition definition = ModuleDefinition.Create("hello", "1.0.0")
        .Request("emit:message.send", "state", "timer.schedule")          // requests only: the grants file decides (D18)
        .Behavior("HelloGreeter", new[] { "living.enter" }, async (call, context) =>
        {
            if (call.IsBefore) { return BehaviorResult.Allow(); }
            await context.SendMessageAsync(call.Party("mover").EntityId, "Hello!", ModuleEvents.System);
            return BehaviorResult.Allow();
        })
        .Start(async context => { /* read state, reconcile, schedule timers (idempotent, D13) */ })
        .Timer(async (fired, context) => { /* timer.fired */ });
    return ModuleRunner.RunProcessAsync(definition, args);
}
```

The module name must equal its folder name. `RunProcessAsync` prints the `--describe` JSON and exits when asked (D67); otherwise it reads
`MUD_MODULE_NAME`, `MUD_MODULE_TOKEN` and `MUD_CORE_SOCKET`, which only core's supervisor sets. There is no hand-run mode (D69); the program
says so and exits with status 3.

## What the runner does, in order

1. `Hello` with the token, `ContractVersion.Current`, the module version and the manifest built from the definition (D17, D24, D18).
   A refusal is logged with core's reason and the process exits with status 2.
2. Opens `Subscribe`, runs `ModuleDefinition.Start` (the module reconciles), declares the module's commands with `DeclareCommands` (when it has any, see "ModuleCommand" below), then calls `Ready` (retrying briefly until the stream is open),
   so core's required-module gate (D21) opens only after reconciliation and registration.
3. Pings every `PingInterval` (5 s by default; core treats 30 s of silence as hung). If pings keep failing for `ConnectionLossGrace` (15 s,
   a flagged default; the owner has not set the grace period, D20) or the stream ends, the process exits with status 1 and core's supervisor
   restarts it with backoff.
4. Handles deliveries one at a time in arrival order, so a handler never races another one of the same module (D62).
   A Before delivery is answered with `SubmitVerdict` (Allow or Deny, a message, emitted events, the `handled` flag for `command.entered`).
   An After delivery needs no verdict; events returned from the handler are sent with `Emit`, caused by the delivery.
   A handler that throws sends no verdict: core's deadline passes and the hook's fail policy applies (D60). The error is logged.
5. `timer.fired` goes to `ModuleDefinition.Timer` (D59, D74). Timers are in core's memory and do not survive a reconnect: recreate them in `Start`.

## The context: named helpers over the wire calls (D40)

| Helper | Wire call | Capability needed (D65) |
|---|---|---|
| `SendMessageAsync(targetId, text, channel)` | Emit `message.send` | `emit:message.send` |
| `SetComponentAsync`, `RemoveComponentAsync` | Emit `component.set` / `component.remove` | `emit:component.set`, `emit:component.remove` (own `<module>.*` names only, D50) |
| `ConcealLivingAsync(livingId)` | Emit `living.conceal` | `emit:living.conceal` (STEALTH.md) |
| `AddFeatureAsync`, `RemoveFeatureAsync` | Emit `feature.add` / `feature.remove` | `emit:feature.add`, `emit:feature.remove` (D72) |
| `MoveEntityAsync` | Emit `entity.move` | `emit:entity.move` |
| `AddBehaviorAsync`, `RemoveBehaviorAsync` | Emit `behavior.add` / `behavior.remove` | `emit:behavior.add`, `emit:behavior.remove` (D55) |
| `EmitAsync(records)` | Emit | `emit:<event name>` for each record |
| `SetStateAsync`, `GetStateAsync` | SetState, GetState | `state` (whole-document replace per key, D73) |
| `ScheduleTimerAsync`, `ScheduleTimerAtAsync`, `CancelTimerAsync` | ScheduleTimer, CancelTimer | `timer.schedule` |
| `GetEntityAsync`, `QueryEntitiesAsync` | GetEntity, QueryEntities | `read` (core still answers Unimplemented, see below) |

State and timer helpers throw `ModuleCallException` with core's own message (which names a missing capability). Emit helpers return the
list of refusals instead of throwing, because core applies the valid events and skips only the refused ones (D61); each refusal is also logged.
`context.IsGranted("state")` tells a module what the grants file allowed, so a module can run with a partial grant (D18).
`ModuleEvents` builds the same records without sending them, for use in a verdict: `BehaviorResult.Deny("...").WithEmitted(ModuleEvents.Message(...))`.
For a `command.entered` line, `BehaviorResult.AllowAndHandled("text")` takes the line and core shows the actor that text, with no `emit:message.send` grant.
Channel names are say, tell, room, combat, system, chat (D44). Payload numbers arrive as floating point (D52).

## The Hello module

Behavior type `HelloGreeter` on hook `living.enter`, attached to a room (or a player) by a builder. In the After phase it greets the mover by name,
counts the move, and keeps the count in the state document `moves` (`{ "count": n }`), which it reads back in `Start`. A timer named `hello-tick`
repeats every minute and logs the count. Grant it `emit:message.send`, `state` and `timer.schedule` in `~/.config/mud/module-grants.yaml`:

```yaml
modules:
  hello:
    - emit:message.send
    - state
    - timer.schedule
```

To try it: `dotnet publish MUD.Modules.Hello -c Release -o <release>/modules/hello`, which produces `modules/hello/hello`; add the grants above;
start core (or `modules rescan` then `modules start hello`); a builder attaches the entry with the existing creator `behavior` command.
Module logs appear in core's log with a `[module:hello]` prefix.

## The test harness

`ModuleTestHarness` (in `MUD.Tests`) runs a module in process, through the SDK's own `ModuleRunner`, against core's real module host on a real
Unix domain socket in a temporary directory. Real: run directory, Kestrel, token and Hello handshake, grants file, the stream, Ping, the
(Module, Type) dictionary, the Before chain with its deadline, verdicts, Emit, state, timers, the game-thread queue. Faked: MongoDB (an in-memory
state repository) and the clock (it starts at the current time and moves only when the test calls `AdvanceClock` or `Clock.Advance`).

```csharp
[Collection("World construction")]
public class MyModuleTests
{
    [Fact]
    public async Task Greets()
    {
        using (var harness = new ModuleTestHarness("hello", "emit:message.send state timer.schedule"))
        {
            await harness.StartAsync(HelloModule.Define());
            Room hall = harness.NewRoom("test.hall");
            harness.Attach(hall, BehaviorHooks.LivingEnter, "HelloGreeter");
            var ann = harness.Place(harness.NewRoom("test.start"), "ann");
            await harness.MoveAsync(ann, hall);
            await harness.WaitForAsync(() => harness.Pump() >= 0 && ann.MessagesSoFar().Any(m => m.Contains("move 1")));
        }
    }
}
```

`HelloModuleTests` also includes one test where core's real `ModuleSupervisor` starts the real Hello program from a published-style folder
as a child process with its token in the environment.

## Hand-over and `module.activated` (card C of the deploy series)

When core hands a running module over to a new build (MODULES 5.3b) the new process starts on *standby*: it says Hello, subscribes, runs `OnStart` and calls `Ready` like any start, but core refuses
its `Emit` and `SetState` calls until it points the game at it (`GetState`, `ScheduleTimer` and `Ping` work). `ModuleContext.EmitAsync` and the helpers on it therefore return refusals and `SetStateAsync`
throws `ModuleCallException` during that time, which every shipped module already handles (Desert and Temple log "state document ... was not saved" and go on). The first delivery after the switch is a
`CoreEvent` named `module.activated` (no behavior); `ModuleRunner` answers it by running `OnStart` once more, now live, and by declaring its commands again (a standby candidate's declaration is refused: core registers a command only from the live instance). **Rule for module authors:** keep `OnStart` idempotent (it already must be, D13) and
do the world-changing part of the start-up in it, because it runs twice in a hand-over: once on standby (writes refused) and once live. Nothing else changes: the definition, the manifest, `Hello` and the
contract number are the same. A module built with the previous SDK logs one "ignored" line for the message and keeps its standby state (see MODULES 5.3b).

The harness has `StartCandidateAsync`, `SwitchToCandidate` and `StopOldInstanceAsync` to run a hand-over in process (see `TheRealHelloModuleIsHandedOverToANewInstanceThatCatchesUpWithTheStateTheOldOneLeft`).

## Notes and limits

- Core fires no event when a player logs in (`World.AddPlayer` enters the room without `entity.move`), so the Hello greeting goes with the move
  into a room that carries the entry, not with the login itself. A login event would be its own core card.
- `GetEntity`, `QueryEntities` and `Log` are still unimplemented on the core side (P4-4 left them out); the SDK helpers for the reads exist and
  will start working when core answers them. `Log` is not wrapped: `context.Log` writes to standard output, which core re-logs.
- The state document, timer, emit and queue numbers are core's flagged defaults (`ModuleHostOptions`), not SDK settings.
- Not verified: a published module under systemd on a host; behavior under load.

## Behavior metadata (card t_76412a51)

`ModuleDefinition.Behavior(type, hooks, handler, metadata)` takes an optional `BehaviorMetadata`, built fluently next to the behavior:

```csharp
.Behavior("DesertTempleTrap", new[] { "living.enter" }, module.OnTrapAsync,
    BehaviorMetadata.For("Temple trap", "A trapped room that drops a walker into a pit.")
        .Describe("Longer plain text.\nA second paragraph.")
        .Hook("living.enter", required: true, note: "Checked before the move.")
        .AppliesTo("room")
        .Text("pit_room", "The key of the room the walker falls to.", required: true)
        .Integer("rearm_after_s", "Seconds until it rearms.", defaultValue: 600, min: 1)
        .Example("{\"pit_room\":\"temple.pit\"}"))
```

`ModuleRunner.Describe` prints it as the optional `behaviors` array of `--describe`; a behavior without metadata prints nothing extra, and `behavior_types` is unchanged.
The metadata describes the behavior only: it grants nothing and does not change how the handler runs. Keep the field names equal to the keys the handler reads from
`call.Config`; the tests of the three modules check that. Details, limits and what core does with bad metadata: `specs/BEHAVIOR_CATALOGUE.md`.

## ModuleBehavior and the module project layout (card t_1e3bebce)

A behavior type of a module is one class: `ModuleBehavior` (abstract; `Type`, `Hooks`, optional `Metadata`, `HandleAsync(BehaviorCall, ModuleContext)`). The module implements it once per behavior type and registers
the instances in its `Define` method with `ModuleDefinition.Behavior(ModuleBehavior)`; the handler runs one delivery at a time exactly as one registered with a lambda. The older
`ModuleDefinition.Behavior(type, hooks, handler, metadata)` overload is unchanged and still the shortest way to a one-off behavior; `ModuleDescribeGoldenTests` registers both side by side.
The constructor of every subclass must say `: base()`: the base constructor captures `[CallerFilePath]`, and only an explicit call records the subclass's file as `source_file`.

```
MUD.Modules.<Name>/
  Program.cs              ModuleRunner.RunProcessAsync(<Name>Module.Define(...), args)
  <Name>Module.cs         wiring: module name, requested capabilities, registration of the behaviors, the module's own start and timer handlers
  <Name>Settings.cs       module-private settings (only when the module has any; Desert has)
  Behaviors/              one file per behavior type: <Type>Behavior.cs = the ModuleBehavior class, its metadata, its handler,
                          and any small state type only that behavior owns (Hello's MoveCount sits beside HelloGreeterBehavior)
  State/                  only when several behaviors share a state type; the file is named for that concept
                          (Desert: Storm and DesertState; Temple: TempleState and Spent)
```

- No subfolders inside `Behaviors/` until it holds more than about five behaviors; then split by what the behavior attaches to (`Rooms/`, `Items/`, `Livings/`), as `MUD.Core/Behaviors` does.
  Today Hello holds 1 behavior, Desert 2 and Temple 2.
- The module class keeps what is not one behavior's: the start-up reconciliation (D13, D74) and the timers, because they work on the state of all behaviors.
- The wire contract and `--describe` do not depend on the layout: only the `source_file` of each behavior changes when a behavior moves (it names the file of the class).

## ModuleCommand: a command the module provides (card t_3cf93e7a)

A module can provide a command of the category `Learned` (MODULES 5.4; the only category there is). A command is one class, `ModuleCommand` (abstract), next to `ModuleBehavior`:

| Member | Meaning |
|---|---|
| `Keywords` | The words that select the command. The first is its name (lower case); the rest are aliases. |
| `HelpText` | What `help <word>` shows a living that knows the command. |
| `Category` | `CommandCategory.Learned` (the default and the only one). |
| `ParseCommand(line)` | Reads the typed line. Returns the arguments, or `null` when the line is not this command's (for example the verb with more words): the SDK then answers Allow, not handled, and core says "Command not recognized." |
| `DoCommandAsync(call, arguments, context)` | Runs it for the actor (`call.Party("actor")`). Answers a `BehaviorResult`: normally `AllowAndHandled(message)` with `WithEmitted(...)` events, exactly as for a `command.entered` behavior. A null answer counts as Allow. |

Register it in `Define` with `ModuleDefinition.Command(ModuleCommand)`; a second command with the same name throws. The module project keeps one file per command in a `Commands/` folder (as `Behaviors/` for behaviors; `HideCommand.cs` is the example).
The runner declares the commands to core before `Ready` and again on `module.activated`; the delivery for a typed line has `CoreEvent.command` set instead of `behavior`, and the runner answers it with `SubmitVerdict` (handled, message, emitted events).
The command runs one delivery at a time like every handler (D62). It must not assume the actor may use it: core only delivers the line of a living that knows the command. A refusal of a keyword (a core command or an earlier module already uses it) is logged by the runner as `Core refused the command '<word>': <reason>`.
A module's `--describe` output lists no commands; they are declared on the wire. The harness (`ModuleTestHarness`) gives the world's command set to the dispatcher, so a test types a line through `Living.ResolveCommand` as `ThievesGuildModuleTests` does.

## Source file of a behavior (card t_30857e54)

`ModuleDefinition.Behavior(type, hooks, handler, metadata)` also captures the file that called it, and a `ModuleBehavior` captures the file of its own class (`[CallerFilePath]`, a trailing optional parameter you do not pass) and `ModuleRunner.Describe` prints it as `source_file` of that behavior's entry in `behaviors`, relative to the repository root (`MUD.Modules.Desert/Behaviors/DesertStormRoomBehavior.cs`). With the lambda overload, register each behavior in the file that implements it so the page shows the right file. The conversion lives in one place, `MUD.Contracts.SourcePaths` (a Windows and a Linux build both give `/` separated paths). The field is optional: a module built before it has none and the Behaviors page shows "path not provided". Core drops a `source_file` that is not a plain relative path (rooted, `..`, markup characters, over 200 characters) and keeps the rest of the entry. Behavior without metadata prints no `source_file` (there is no entry to put it in).
