namespace MUD.Core.GameObjects
{
    public enum EquipOutcome
    {
        Done,
        NotAvailable,   // the item is not in the list the action takes it from (carried for wear and wield, worn for remove, held for lower)
        NotWearable,
        NotWieldable,
        SlotTaken,      // Blocker is the worn item that already covers Slot
        HandsBusy       // Blocker is the held item in the way
    }

    // What Wear, Remove, Wield and Lower did, precisely enough for a command to word it. The rules never produce text.
    public sealed class EquipResult
    {
        public EquipOutcome Outcome { get; private set; }
        public InventoryItem Item { get; private set; }
        public InventoryItem Blocker { get; private set; }
        public string Slot { get; private set; }
        public Grip Grip { get; private set; }

        public bool Succeeded { get { return Outcome == EquipOutcome.Done; } }

        private EquipResult(EquipOutcome outcome, InventoryItem item) { Outcome = outcome; Item = item; }

        public static EquipResult Done(InventoryItem item) { return new EquipResult(EquipOutcome.Done, item); }
        public static EquipResult DoneHolding(InventoryItem item, Grip grip) { return new EquipResult(EquipOutcome.Done, item) { Grip = grip }; }
        public static EquipResult Failed(EquipOutcome outcome, InventoryItem item) { return new EquipResult(outcome, item); }
        public static EquipResult SlotBlocked(InventoryItem item, InventoryItem blocker, string slot) { return new EquipResult(EquipOutcome.SlotTaken, item) { Blocker = blocker, Slot = slot }; }
        public static EquipResult HandBlocked(InventoryItem item, InventoryItem blocker) { return new EquipResult(EquipOutcome.HandsBusy, item) { Blocker = blocker }; }
    }
}
