namespace MUD.Core.Skills
{
    // The word for a skill level (specs/SKILLS.md 3.4): a band starts at its lower number, so 300 is expert and 600 is great master.
    // No band name is stored.
    public sealed class SkillBand
    {
        public static readonly SkillBand Beginner = new SkillBand("beginner");
        public static readonly SkillBand Expert = new SkillBand("expert");
        public static readonly SkillBand GreatMaster = new SkillBand("great master");

        public const int ExpertFrom = 300;
        public const int GreatMasterFrom = 600;

        public string Name { get; }

        private SkillBand(string name) { Name = name; }

        /// <summary>The band a level falls in: 0 to 299 beginner, 300 to 599 expert, 600 and above great master. A level below 0 is beginner.</summary>
        public static SkillBand ForLevel(int level)
        {
            return level >= GreatMasterFrom ? GreatMaster : level >= ExpertFrom ? Expert : Beginner;
        }

        public override string ToString() { return Name; }
    }
}
