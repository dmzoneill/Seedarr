using System;
using System.Text.Json;
using NzbDrone.Core.MediaEnrichment;

namespace NzbDrone.Core.ArrIntegration;

internal static class ArrLookupResultMatcher
{
    public static bool TryGetMatchingResult(
        JsonElement results,
        string query,
        Func<JsonElement, string> titleSelector,
        out JsonElement match)
    {
        match = default;
        if (results.ValueKind != JsonValueKind.Array || titleSelector == null)
        {
            return false;
        }

        foreach (var item in results.EnumerateArray())
        {
            var title = titleSelector(item);
            if (TorrentMediaTitle.ContainsTitle(query, title))
            {
                match = item;
                return true;
            }
        }

        return false;
    }
}
