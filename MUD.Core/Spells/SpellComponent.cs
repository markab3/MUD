namespace MUD.Core.Spells
{
    // A material component of a spell (specs/SPELLS.md section 4): the id of an item template (InventoryItem.TemplateId) of which the caster must have an
    // item on the person, and whether that item is used up when the last step has run.
    public sealed class SpellComponent
    {
        public string TemplateKey { get; }
        public bool Consumed { get; }

        public SpellComponent(string templateKey, bool consumed)
        {
            TemplateKey = templateKey;
            Consumed = consumed;
        }
    }
}
