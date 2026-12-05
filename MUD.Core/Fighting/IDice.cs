namespace MUD.Core.Fighting
{
    // The source of chance for combat (specs/WOUNDS.md section 6). Tests give a fake that returns fixed values.
    public interface IDice
    {
        // A whole number from 0 to maxInclusive, both ends possible.
        int Next(int maxInclusive);
    }
}
