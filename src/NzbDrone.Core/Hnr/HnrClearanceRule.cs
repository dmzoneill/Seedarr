namespace NzbDrone.Core.Hnr;

public class HnrClearanceRule
{
    public HnrClearanceMode Mode { get; set; } = HnrClearanceMode.Time;

    public long? RequiredSeedSeconds { get; set; }

    public double? RequiredRatio { get; set; }

    public static HnrClearanceRule Time(long requiredSeedSeconds)
    {
        return new HnrClearanceRule
        {
            Mode = HnrClearanceMode.Time,
            RequiredSeedSeconds = requiredSeedSeconds
        };
    }

    public static HnrClearanceRule TimeOrRatio(long requiredSeedSeconds, double requiredRatio)
    {
        return new HnrClearanceRule
        {
            Mode = HnrClearanceMode.TimeOrRatio,
            RequiredSeedSeconds = requiredSeedSeconds,
            RequiredRatio = requiredRatio
        };
    }

    public static HnrClearanceRule UntilAbsent()
    {
        return new HnrClearanceRule { Mode = HnrClearanceMode.UntilAbsent };
    }

    public bool IsSatisfied(long remainingSeedSeconds, double? ratio)
    {
        var remainingMet = remainingSeedSeconds <= 0;
        var ratioValue = ratio ?? 0;
        var ratioMet = RequiredRatio.HasValue && RequiredRatio.Value > 0 && ratioValue >= RequiredRatio.Value;

        return Mode switch
        {
            HnrClearanceMode.Time => remainingMet,
            HnrClearanceMode.Ratio => ratioMet,
            HnrClearanceMode.TimeOrRatio => remainingMet || ratioMet,
            HnrClearanceMode.TimeAndRatio => remainingMet && ratioMet,
            HnrClearanceMode.UntilAbsent => false,
            _ => remainingMet
        };
    }
}
