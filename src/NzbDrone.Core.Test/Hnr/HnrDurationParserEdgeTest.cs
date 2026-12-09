using System;
using NUnit.Framework;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrDurationParserEdgeTest
{
    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    [TestCase("no numbers here")]
    [TestCase("/10 h")]
    [TestCase("10/")]
    [TestCase("1.2.3 / 5")]
    public void current_required_rejects_unparseable_text(string text)
    {
        Assert.That(HnrDurationParser.TryParseCurrentRequired(text, out var current, out var required), Is.False);
        Assert.That(current, Is.EqualTo(0));
        Assert.That(required, Is.EqualTo(0));
    }

    [TestCase("5h / 2d", 5 * 3600L, 2 * 86400L)]
    [TestCase("10/20", 10 * 3600L, 20 * 3600L)]
    [TestCase("3 / 5 h", 3 * 3600L, 5 * 3600L)]
    [TestCase("5 / 10 days", 5 * 86400L, 10 * 86400L)]
    [TestCase("1 / 2 w", 604800L, 2 * 604800L)]
    [TestCase("1.5 / 2 weeks", 907200L, 2 * 604800L)]
    [TestCase("4 hrs / 10 HOURS", 4 * 3600L, 10 * 3600L)]
    public void current_required_converts_units_to_seconds(string text, long expectedCurrent, long expectedRequired)
    {
        Assert.That(HnrDurationParser.TryParseCurrentRequired(text, out var current, out var required), Is.True);
        Assert.That(current, Is.EqualTo(expectedCurrent));
        Assert.That(required, Is.EqualTo(expectedRequired));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    [TestCase("abc")]
    [TestCase("12")]
    public void duration_rejects_text_without_a_unit(string text)
    {
        Assert.That(HnrDurationParser.TryParseDuration(text, out var seconds), Is.False);
        Assert.That(seconds, Is.EqualTo(0));
    }

    [TestCase("45 s", 45L)]
    [TestCase("30 secs", 30L)]
    [TestCase("2 seconds", 2L)]
    [TestCase("5 m", 300L)]
    [TestCase("5 mins", 300L)]
    [TestCase("90 minutes 30 secs", 5430L)]
    [TestCase("2 hrs", 7200L)]
    [TestCase("2 HOURS", 7200L)]
    [TestCase("3 days", 259200L)]
    [TestCase("1w 1d", 604800L + 86400L)]
    [TestCase("1.2.3 h 5 m", 300L)]
    public void duration_sums_every_token(string text, long expectedSeconds)
    {
        Assert.That(HnrDurationParser.TryParseDuration(text, out var seconds), Is.True);
        Assert.That(seconds, Is.EqualTo(expectedSeconds));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("  ")]
    [TestCase("10 hours")]
    [TestCase("ago")]
    public void last_action_rejects_text_that_is_not_a_relative_time(string text)
    {
        Assert.That(HnrDurationParser.TryParseLastAction(text, out var at), Is.False);
        Assert.That(at, Is.EqualTo(default(DateTime)));
    }

    [Test]
    public void last_action_subtracts_the_duration_from_now()
    {
        var before = DateTime.UtcNow;
        Assert.That(HnrDurationParser.TryParseLastAction("  2 hours ago  ", out var at), Is.True);
        var after = DateTime.UtcNow;
        Assert.That(at, Is.GreaterThanOrEqualTo(before.AddHours(-2)).And.LessThanOrEqualTo(after.AddHours(-2)));
    }

    [TestCase(0L, "cleared")]
    [TestCase(-5L, "cleared")]
    [TestCase(30L, "1m")]
    [TestCase(120L, "2m")]
    [TestCase(3600L, "1h")]
    [TestCase(3660L, "1h 1m")]
    [TestCase(7200L, "2h")]
    [TestCase(86400L, "1d")]
    [TestCase(90000L, "1d 1h")]
    [TestCase(604800L, "1w")]
    [TestCase(691200L, "1w 1d")]
    [TestCase(608400L, "1w")]
    public void format_remaining_picks_the_largest_units(long seconds, string expected)
    {
        Assert.That(HnrDurationParser.FormatRemaining(seconds), Is.EqualTo(expected));
    }
}
