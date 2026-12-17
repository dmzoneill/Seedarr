namespace NzbDrone.Core.Hnr;

public enum HnrObligationState
{
    Obligated = 0,
    NeedsReview = 1,
    Missing = 2,
    FilesMissing = 3,
    Released = 4,
    Ignored = 5,
    CleanupPending = 6
}
