namespace MUD.Core.Modules
{
    /// <summary>What <see cref="HandOverPlanner.Prepare"/> found.</summary>
    public enum HandOverPlanResult
    {
        /// <summary>The new build is valid and a hand-over is reserved for this module; BeginHandOver starts it, CancelHandOver gives it up.</summary>
        Ready,
        /// <summary>The running build is the new build: nothing to do.</summary>
        NoChange,
        NotFound,
        Refused,
        Unavailable
    }

    /// <summary>The answer of the hand-over pre-check: the reservation, or a fixed message saying why there is none.</summary>
    public sealed class HandOverPlanInfo
    {
        public HandOverPlanResult Result;
        public string Message = string.Empty;
        public string OldVersion = string.Empty;
        public string NewVersion = string.Empty;

        public HandOverPlanInfo() { }

        public HandOverPlanInfo(HandOverPlanResult result, string message)
        {
            Result = result;
            Message = message;
        }
    }
}
