namespace NzbDrone.Core.Hnr;

public enum HnrClearanceMode
{
    Time = 0,
    Ratio = 1,
    TimeOrRatio = 2,
    TimeAndRatio = 3,
    UntilAbsent = 4
}
