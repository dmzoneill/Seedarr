namespace NzbDrone.Core.Hnr;

public class HnrSettingsField
{
    public string Key { get; set; }

    public string Label { get; set; }

    public string Type { get; set; } = "string";

    public string HelpText { get; set; }

    public string DefaultValue { get; set; }

    public bool Secret { get; set; }

    public static HnrSettingsField String(string key, string label, string help = null, string defaultValue = null, bool secret = false)
    {
        return new HnrSettingsField { Key = key, Label = label, Type = "string", HelpText = help, DefaultValue = defaultValue, Secret = secret };
    }

    public static HnrSettingsField Number(string key, string label, string help = null, string defaultValue = null)
    {
        return new HnrSettingsField { Key = key, Label = label, Type = "number", HelpText = help, DefaultValue = defaultValue };
    }

    public static HnrSettingsField Boolean(string key, string label, string help = null, bool defaultValue = false)
    {
        return new HnrSettingsField { Key = key, Label = label, Type = "boolean", HelpText = help, DefaultValue = defaultValue ? "true" : "false" };
    }

    public static HnrSettingsField TextArea(string key, string label, string help = null, bool secret = false)
    {
        return new HnrSettingsField { Key = key, Label = label, Type = "textarea", HelpText = help, Secret = secret };
    }
}
