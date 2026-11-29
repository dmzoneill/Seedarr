namespace NzbDrone.Core.Hnr;

public class HnrListColumn
{
    public string Key { get; set; }

    public string Label { get; set; }

    public string Field { get; set; }

    public static HnrListColumn From(string key, string label, string field = null)
    {
        return new HnrListColumn
        {
            Key = key,
            Label = label,
            Field = field ?? key
        };
    }
}
