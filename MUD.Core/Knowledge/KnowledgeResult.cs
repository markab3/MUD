namespace MUD.Core.Knowledge
{
    public enum KnowledgeOutcome
    {
        Added,
        GuidInvalid,      // not 32 lowercase hex digits
        GuidAlreadyAdded, // an item with this guid is already in the list; nothing was merged or replaced
        NoTags,
        TagInvalid,
        TagRepeated,      // the same tag twice in one item
        AmountInvalid     // below 1 or above the int32 limit
    }

    // What adding a knowledge item did, in the style of EquipResult. Refusal is the plain sentence for a refused add (empty when added).
    public sealed class KnowledgeResult
    {
        public KnowledgeOutcome Outcome { get; private set; }
        public string Refusal { get; private set; }

        public bool Added { get { return Outcome == KnowledgeOutcome.Added; } }

        private KnowledgeResult(KnowledgeOutcome outcome, string refusal) { Outcome = outcome; Refusal = refusal; }

        public static KnowledgeResult Done() { return new KnowledgeResult(KnowledgeOutcome.Added, string.Empty); }
        public static KnowledgeResult Refused(KnowledgeOutcome outcome, string sentence) { return new KnowledgeResult(outcome, sentence); }
    }
}
