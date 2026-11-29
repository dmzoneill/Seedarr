using System.Collections.Generic;

namespace NzbDrone.Core.Hnr;

public class HnrListResult
{
    public bool Success { get; set; }

    public string Error { get; set; }

    public List<HnrRow> Rows { get; set; } = new();

    public HnrClearanceRule DefaultClearanceRule { get; set; }

    public int PagesFetched { get; set; }
}

public class HnrSessionResult
{
    public bool Success { get; set; }

    public string Mode { get; set; }

    public string Error { get; set; }

    public int? HttpStatus { get; set; }
}
