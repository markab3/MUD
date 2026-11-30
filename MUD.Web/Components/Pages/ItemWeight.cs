namespace MUD.Web.Components.Pages;

// An item weight as the website shows it. The stored unit is 0.1 oz (40 = 4 oz, as core's ItemProperties); a person reads ounces, and
// pounds and ounces once it is more than 16 oz.
public readonly record struct ItemWeight(int Tenths)
{
    public const int Max = short.MaxValue;

    // "4 oz", "0 oz", "2.5 oz", "2 lb 3 oz" (350 tenths = 35 oz). Out of range values are clamped to 0..Max.
    public string Text
    {
        get
        {
            var tenths = Math.Clamp(Tenths, 0, Max);
            var ounces = tenths / 10;
            var rest = tenths % 10;
            if (tenths <= 160) { return Ounces(ounces, rest); }
            return ounces / 16 + " lb " + Ounces(ounces % 16, rest);
        }
    }

    private static string Ounces(int whole, int tenth) => whole + (tenth == 0 ? string.Empty : "." + tenth) + " oz";
}
