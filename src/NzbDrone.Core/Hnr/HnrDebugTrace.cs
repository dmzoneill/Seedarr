using System;
using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public class HnrDebugTrace
{
    public DateTime StartedAt { get; set; } = DateTime.UtcNow;

    public DateTime? FinishedAt { get; set; }

    public long DurationMs { get; set; }

    public bool Ok { get; set; }

    public string Error { get; set; }

    public HnrSessionDebug Session { get; set; } = new();

    public List<HnrHttpDebug> Http { get; set; } = new();

    public HnrParseDebug Parse { get; set; } = new();

    public HnrMatchDebug Match { get; set; } = new();

    public List<HnrDebugLogLine> Log { get; set; } = new();

    public string HtmlPreview { get; set; }

    public void Line(string message)
    {
        Log.Add(new HnrDebugLogLine
        {
            Timestamp = DateTime.UtcNow,
            Message = message ?? string.Empty
        });
    }

    public void Complete(bool ok, string error = null)
    {
        Ok = ok;
        Error = error;
        FinishedAt = DateTime.UtcNow;
        DurationMs = (long)(FinishedAt.Value - StartedAt).TotalMilliseconds;
    }
}

public class HnrSessionDebug
{
    public string Mode { get; set; }

    public bool CookiePresent { get; set; }

    public string LoginUrl { get; set; }

    public int? HttpStatus { get; set; }

    public string RedirectedTo { get; set; }

    public string Error { get; set; }
}

public class HnrHttpDebug
{
    public string Method { get; set; }

    public string Url { get; set; }

    public int Status { get; set; }

    public long Bytes { get; set; }

    public long ElapsedMs { get; set; }
}

public class HnrParseDebug
{
    public string RowSelector { get; set; }

    public int RowsFound { get; set; }

    public int RowsEmitted { get; set; }

    public List<string> UnmappedColumns { get; set; } = new();

    public List<string> Warnings { get; set; } = new();
}

public class HnrMatchDebug
{
    public int Matched { get; set; }

    public int Missing { get; set; }

    public int NeedsReview { get; set; }

    public int Ignored { get; set; }

    public List<string> Reasons { get; set; } = new();
}

public class HnrDebugLogLine
{
    public DateTime Timestamp { get; set; }

    public string Message { get; set; }
}
