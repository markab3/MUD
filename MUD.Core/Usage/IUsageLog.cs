using System;

namespace MUD.Core.Usage
{
    /// <summary>Where the Claude plan usage history comes from. Tests fake it; production reads the file the usage cron job appends to.</summary>
    public interface IUsageLog
    {
        /// <summary>The history for the last <paramref name="window"/> up to <paramref name="now"/> (epoch seconds). Reads on every call.</summary>
        UsageReport Read(TimeSpan window, double now);
    }
}
