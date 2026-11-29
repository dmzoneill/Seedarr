using System;
using System.Collections.Generic;
using System.Text.Json;

namespace NzbDrone.Core.Hnr;

public static class HnrExtraSettings
{
    public static Dictionary<string, string> Parse(HnrPluginInstance settings)
    {
        if (settings == null || string.IsNullOrWhiteSpace(settings.ExtraSettingsJson))
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(settings.ExtraSettingsJson);
            return parsed == null
                ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string>(parsed, StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    public static string Get(HnrPluginInstance settings, string key)
    {
        var map = Parse(settings);
        return map.TryGetValue(key, out var value) ? value : null;
    }

    public static string Serialize(Dictionary<string, string> values)
    {
        values ??= new Dictionary<string, string>();
        return JsonSerializer.Serialize(values);
    }
}
