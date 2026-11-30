using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;

namespace MUD.Modules.Sdk
{
    /// <summary>
    /// One behavior type a module provides: its type name, the hooks it runs for, what it says about itself for the catalogue, and the handler.
    /// A module implements it once per behavior type, in its own file under the module project's Behaviors folder, and registers the instance
    /// with ModuleDefinition.Behavior(ModuleBehavior). The file of the subclass is captured when it is built and printed as source_file in
    /// --describe, so the catalogue always points at the one file that holds the whole behavior (code, metadata, its own state).
    /// The handler runs one delivery at a time (D62), exactly as for a handler registered with the lambda overload.
    /// </summary>
    public abstract class ModuleBehavior
    {
        /// <summary>
        /// Captures the file of the subclass. The compiler fills [CallerFilePath] with the file that contains the base constructor call, but only when the call is
        /// written out: every subclass constructor must say ": base()" (an implicit call leaves the path empty and --describe then prints no source_file).
        /// </summary>
        protected ModuleBehavior([CallerFilePath] string sourceFile = "")
        {
            SourceFile = MUD.Contracts.SourcePaths.Relative(sourceFile);
        }

        /// <summary>The behavior type name builders use in an entry, for example "DesertStormRoom".</summary>
        public abstract string Type { get; }

        /// <summary>The hooks the behavior runs for, for example "living.enter".</summary>
        public abstract IReadOnlyList<string> Hooks { get; }

        /// <summary>What the module says about the behavior for the catalogue (see BehaviorMetadata); null prints only the type name.</summary>
        public virtual BehaviorMetadata Metadata { get { return null; } }

        /// <summary>The file that declares the behavior, relative to the repository root (empty when it cannot be told).</summary>
        public string SourceFile { get; }

        /// <summary>Answers one delivery. Before handlers answer Allow or Deny; After handlers answer Allow with optional emitted events.</summary>
        public abstract Task<BehaviorResult> HandleAsync(BehaviorCall call, ModuleContext context);
    }
}
