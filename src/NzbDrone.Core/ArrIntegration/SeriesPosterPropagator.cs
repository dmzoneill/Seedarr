using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NzbDrone.Core.MediaEnrichment;
using NzbDrone.Core.Torrents;

namespace NzbDrone.Core.ArrIntegration;

public static class SeriesPosterPropagator
{
    private static readonly JsonSerializerOptions MetadataJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static bool HasPoster(string dataJson)
    {
        return TryGetPosterUrl(dataJson, out _);
    }

    public static bool TryGetPosterUrl(string dataJson, out string posterUrl)
    {
        posterUrl = null;
        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(dataJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (TryReadString(doc.RootElement, "PosterUrl", out posterUrl) ||
                TryReadString(doc.RootElement, "posterUrl", out posterUrl))
            {
                return !string.IsNullOrWhiteSpace(posterUrl);
            }
        }
        catch (JsonException)
        {
            return false;
        }

        return false;
    }

    public static string EpisodeSeriesKey(string releaseTitle)
    {
        var parsed = ReleaseTitleParser.Parse(releaseTitle);
        if (parsed == null)
        {
            return null;
        }

        if (!string.Equals(parsed.ReleaseType, "Series", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(parsed.ReleaseType, "Anime", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return NormalizeTitle(parsed.CleanTitle);
    }

    public static string NormalizeTitle(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var parsed = ReleaseTitleParser.Parse(title);
        var clean = parsed != null && !string.IsNullOrWhiteSpace(parsed.CleanTitle)
            ? parsed.CleanTitle
            : title;
        return CanonicalSeriesKey(clean);
    }

    public static string CanonicalSeriesKey(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var clean = title.ToLowerInvariant()
            .Replace("'", string.Empty, StringComparison.Ordinal)
            .Replace("\u2019", string.Empty, StringComparison.Ordinal)
            .Replace("`", string.Empty, StringComparison.Ordinal);
        clean = Regex.Replace(clean, @"[^\p{L}\p{N}]+", " ", RegexOptions.None, TimeSpan.FromSeconds(1));
        clean = Regex.Replace(clean, @"\s+", " ", RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        var withoutYear = Regex.Replace(clean, @"\s+(?:19|20)\d{2}$", string.Empty, RegexOptions.None, TimeSpan.FromSeconds(1)).Trim();
        if (withoutYear.Length >= 3)
        {
            clean = withoutYear;
        }

        return clean.Length >= 3 ? clean : null;
    }

    public static string MergeMetadata(string existingJson, MediaMetadata metadata)
    {
        if (metadata == null)
        {
            return existingJson;
        }

        if (string.IsNullOrWhiteSpace(existingJson))
        {
            return JsonSerializer.Serialize(metadata);
        }

        JsonObject existing;
        try
        {
            existing = JsonNode.Parse(existingJson) as JsonObject;
        }
        catch (JsonException)
        {
            return JsonSerializer.Serialize(metadata);
        }

        if (existing == null)
        {
            return JsonSerializer.Serialize(metadata);
        }

        if (JsonSerializer.SerializeToNode(metadata) is not JsonObject incoming)
        {
            return existingJson;
        }

        var changed = false;
        foreach (var property in incoming)
        {
            if (IsEmptyNode(property.Value))
            {
                continue;
            }

            if (!existing.TryGetPropertyValue(property.Key, out var current) || IsEmptyNode(current))
            {
                existing[property.Key] = property.Value?.DeepClone();
                changed = true;
            }
        }

        return changed ? existing.ToJsonString() : existingJson;
    }

    public static List<DownloadHistory> Apply(IEnumerable<DownloadHistory> rows)
    {
        var updated = new List<DownloadHistory>();
        if (rows == null)
        {
            return updated;
        }

        var list = new List<DownloadHistory>();
        var donors = new Dictionary<string, MediaMetadata>(StringComparer.OrdinalIgnoreCase);
        var donorsByTvdb = new Dictionary<int, MediaMetadata>();
        foreach (var row in rows)
        {
            if (row == null)
            {
                continue;
            }

            list.Add(row);
            if (!TryReadMetadata(row.DataJson, out var metadata) ||
                metadata == null ||
                string.IsNullOrWhiteSpace(metadata.PosterUrl) ||
                !IsSeries(metadata, row.Title))
            {
                continue;
            }

            var key = NormalizeTitle(metadata.Title);
            if (!string.IsNullOrEmpty(key))
            {
                donors.TryAdd(key, metadata);
            }

            var releaseKey = EpisodeSeriesKey(row.Title);
            if (!string.IsNullOrEmpty(releaseKey))
            {
                donors.TryAdd(releaseKey, metadata);
            }

            if (metadata.TvdbId is int tvdbId && tvdbId > 0)
            {
                donorsByTvdb.TryAdd(tvdbId, metadata);
            }
        }

        if (donors.Count == 0 && donorsByTvdb.Count == 0)
        {
            return updated;
        }

        foreach (var row in list)
        {
            if (HasPoster(row.DataJson))
            {
                continue;
            }

            MediaMetadata donor = null;
            if (TryReadMetadata(row.DataJson, out var existing) &&
                existing?.TvdbId is int existingTvdb &&
                existingTvdb > 0)
            {
                donorsByTvdb.TryGetValue(existingTvdb, out donor);
            }

            if (donor == null)
            {
                var key = EpisodeSeriesKey(row.Title);
                if (string.IsNullOrEmpty(key) || !donors.TryGetValue(key, out donor))
                {
                    continue;
                }
            }

            var merged = MergeMetadata(row.DataJson, donor);
            if (string.Equals(merged, row.DataJson, StringComparison.Ordinal) || !HasPoster(merged))
            {
                continue;
            }

            row.DataJson = merged;
            updated.Add(row);
        }

        return updated;
    }

    private static bool TryReadMetadata(string dataJson, out MediaMetadata metadata)
    {
        metadata = null;
        if (string.IsNullOrWhiteSpace(dataJson))
        {
            return false;
        }

        try
        {
            metadata = JsonSerializer.Deserialize<MediaMetadata>(dataJson, MetadataJsonOptions);
            return metadata != null;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool IsSeries(MediaMetadata metadata, string releaseTitle)
    {
        var type = metadata.MediaType ?? string.Empty;
        if (type.Contains("movie", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("album", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("book", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("artist", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (type.Contains("series", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("tv", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("sonarr", StringComparison.OrdinalIgnoreCase) ||
            type.Contains("whisparr", StringComparison.OrdinalIgnoreCase) ||
            (metadata.TvdbId.HasValue && metadata.TvdbId.Value > 0))
        {
            return true;
        }

        return !string.IsNullOrEmpty(EpisodeSeriesKey(releaseTitle));
    }

    private static bool TryReadString(JsonElement element, string name, out string value)
    {
        value = null;
        if (!element.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString();
        return true;
    }

    private static bool IsEmptyNode(JsonNode node)
    {
        if (node == null)
        {
            return true;
        }

        if (node is JsonArray array)
        {
            return array.Count == 0;
        }

        if (node is JsonValue value)
        {
            if (value.TryGetValue<string>(out var text))
            {
                return string.IsNullOrWhiteSpace(text);
            }

            if (value.TryGetValue<int>(out var number))
            {
                return number == 0;
            }

            if (value.TryGetValue<long>(out var longNumber))
            {
                return longNumber == 0;
            }

            if (value.TryGetValue<double>(out var doubleNumber))
            {
                return doubleNumber == 0;
            }
        }

        return false;
    }
}
