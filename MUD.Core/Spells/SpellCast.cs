using System.Linq;
using MUD.Core.GameObjects;

namespace MUD.Core.Spells
{
    // One cast in progress (specs/SPELLS.md section 3): runtime only, never stored. CastingState.BeginCasting makes it and it stays in CastingState.Current until the
    // effect has run or something interrupts it. The caster's heartbeat calls Beat. Game thread only.
    public sealed class SpellCast
    {
        private readonly Living _caster;
        private readonly CastingState _state;
        private readonly GameObject _target;
        private int _next;
        private int _wait;

        public Spell Spell { get; }

        public SpellCast(Living caster, CastingState state, Spell spell, GameObject target)
        {
            _caster = caster;
            _state = state;
            Spell = spell;
            _target = target;
            _wait = spell.Steps.Count > 0 ? spell.Steps[0].DelayBeats : 0;
        }

        // Starts the cast: the steps that are due now (delay 0) are shown.
        public void Begin() { RunDue(); }

        // One heartbeat: the wait counts down and the steps that are due are shown.
        public void Beat()
        {
            if (_wait > 0) { _wait--; }
            RunDue();
        }

        // Shows every step whose wait is over; when the last has been shown the cast is finished.
        private void RunDue()
        {
            while (_next < Spell.Steps.Count && _wait == 0)
            {
                SpellStep step = Spell.Steps[_next];
                _next++;
                if (step.CasterMessage.Length > 0) { _caster.ReceiveMessage(Fill(step.CasterMessage)); }
                if (step.RoomMessage.Length > 0 && _caster.CurrentLocation != null) { _caster.CurrentLocation.TellRoom(Fill(step.RoomMessage), new Living[] { _caster }); }
                if (_next < Spell.Steps.Count) { _wait = Spell.Steps[_next].DelayBeats; }
            }
            if (_next >= Spell.Steps.Count) { Finish(); }
        }

        // After the last step: the consumed components go, the effect runs and the mastery rises. The components are taken only here, so an
        // interrupted cast takes none. A consumed component that is no longer on the person is not replaced and does not stop the effect.
        private void Finish()
        {
            _state.EndCast();
            foreach (SpellComponent component in Spell.Components.Where(c => c.Consumed))
            {
                InventoryItem item = _caster.ItemsOnPerson().FirstOrDefault(i => i.TemplateId == component.TemplateKey);
                if (item != null) { _caster.RemoveFromPerson(item); }
            }
            Spell.Effect(_caster, _target);
            _caster.Mastery.Add(Spell.Key, Spell.MasteryGainPerCast);
            (_caster as Player)?.Save(true);
        }

        // {caster} is the caster's name with a capital (it starts a sentence), {target} the target's name as others see it.
        private string Fill(string text)
        {
            string target = _target is Living ? ((Living)_target).DisplayName : _target is InventoryItem ? ((InventoryItem)_target).ShortDescription : string.Empty;
            return text.Replace("{caster}", _caster.SentenceDisplayName).Replace("{target}", target);
        }
    }
}
