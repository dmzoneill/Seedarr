using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace NzbDrone.Core.Hnr;

public static class HnrDurationParser
{
    private static readonly Regex CurrentRequired = new(
        @"(?<current>[\d.]+)\s*(?:hours?|hrs?|h)?\s*/\s*(?<required>[\d.]+)\s*(?<unit>hours?|hrs?|h|days?|d|weeks?|w)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex Ago = new(
        @"ago\s*$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    private static readonly Regex Token = new(
        @"(?<value>[\d.]+)\s*(?<unit>weeks?|w|days?|d|hours?|hrs?|h|minutes?|mins?|m|seconds?|secs?|s)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled,
        TimeSpan.FromSeconds(1));

    public static bool TryParseCurrentRequired(string text, out long currentSeconds, out long requiredSeconds)
    {
        currentSeconds = 0;
        requiredSeconds = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (TryParseSplitCurrentRequired(text, out currentSeconds, out requiredSeconds))
        {
            return true;
        }

        var match = CurrentRequired.Match(text);
        if (!match.Success ||
            !TryParseNumber(match.Groups["current"].Value, out var current) ||
            !TryParseNumber(match.Groups["required"].Value, out var required))
        {
            return false;
        }

        var unitSeconds = UnitToSeconds(match.Groups["unit"].Value);
        currentSeconds = (long)(current * unitSeconds);
        requiredSeconds = (long)(required * unitSeconds);
        return true;
    }

    private static bool TryParseSplitCurrentRequired(string text, out long currentSeconds, out long requiredSeconds)
    {
        currentSeconds = 0;
        requiredSeconds = 0;
        var slash = text.IndexOf('/');
        if (slash <= 0 || slash >= text.Length - 1)
        {
            return false;
        }

        return TryParseDuration(text.Substring(0, slash), out currentSeconds) &&
               TryParseDuration(text.Substring(slash + 1), out requiredSeconds);
    }

    public static bool TryParseDuration(string text, out long seconds)
    {
        seconds = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var total = 0L;
        var found = false;
        foreach (Match match in Token.Matches(text))
        {
            if (!TryParseNumber(match.Groups["value"].Value, out var value))
            {
                continue;
            }

            total += (long)(value * UnitToSeconds(match.Groups["unit"].Value));
            found = true;
        }

        seconds = total;
        return found;
    }

    public static bool TryParseLastAction(string text, out DateTime lastActionAt)
    {
        lastActionAt = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (!Ago.IsMatch(text.Trim()) || !TryParseDuration(text, out var seconds))
        {
            return false;
        }

        lastActionAt = DateTime.UtcNow.AddSeconds(-seconds);
        return true;
    }

    public static string FormatRemaining(long seconds)
    {
        if (seconds <= 0)
        {
            return "cleared";
        }

        var remaining = TimeSpan.FromSeconds(seconds);
        if (remaining.TotalDays >= 7)
        {
            var weeks = (int)(remaining.TotalDays / 7);
            var days = remaining.Days % 7;
            return days > 0 ? $"{weeks}w {days}d" : $"{weeks}w";
        }

        if (remaining.TotalHours >= 24)
        {
            return remaining.Hours > 0 ? $"{remaining.Days}d {remaining.Hours}h" : $"{remaining.Days}d";
        }

        if (remaining.TotalHours >= 1)
        {
            return remaining.Minutes > 0 ? $"{(int)remaining.TotalHours}h {remaining.Minutes}m" : $"{(int)remaining.TotalHours}h";
        }

        return $"{Math.Max(1, remaining.Minutes)}m";
    }

    private static bool TryParseNumber(string value, out double number)
    {
        return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    private static double UnitToSeconds(string unit)
    {
        if (string.IsNullOrWhiteSpace(unit))
        {
            return 3600;
        }

        return unit.Trim().ToLowerInvariant() switch
        {
            "w" or "week" or "weeks" => 7d * 24 * 3600,
            "d" or "day" or "days" => 24d * 3600,
            "h" or "hr" or "hrs" or "hour" or "hours" => 3600,
            "m" or "min" or "mins" or "minute" or "minutes" => 60,
            "s" or "sec" or "secs" or "second" or "seconds" => 1,
            _ => 3600
        };
    }
}
