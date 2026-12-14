namespace Backend.Persistence.Entities.Content;

public enum SubmissionWindowState
{
    NotYetOpen,
    Open,
    Closed
}

public readonly record struct CodingSubmissionWindow(DateTime? AvailableFrom, DateTime? AvailableUntil)
{
    public SubmissionWindowState StateAt(DateTime now)
    {
        if (now < AvailableFrom)
            return SubmissionWindowState.NotYetOpen;
        return now >= AvailableUntil ? SubmissionWindowState.Closed : SubmissionWindowState.Open;
    }
}
