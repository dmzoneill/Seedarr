using System;
using System.Net;
using NUnit.Framework;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrCookieParserEdgeTest
{
    [TestCase(null, "tracker.example")]
    [TestCase("", "tracker.example")]
    [TestCase("   ", "tracker.example")]
    [TestCase("uid=1", null)]
    [TestCase("uid=1", " ")]
    public void parse_returns_nothing_for_blank_input(string cookieText, string host)
    {
        Assert.That(HnrCookieParser.Parse(cookieText, host), Is.Empty);
    }

    [Test]
    public void parse_skips_comments_pairs_without_a_name_and_meta_attributes()
    {
        var text = "# a comment; novalue; =orphan; Path=/; Domain=x.example; Expires=tomorrow; Max-Age=5; " +
                   "Secure=1; HttpOnly=1; SameSite=Lax; uid=42";
        var cookies = HnrCookieParser.Parse(text, "tracker.example");
        Assert.That(cookies.Count, Is.EqualTo(1));
        Assert.That(cookies[0].Name, Is.EqualTo("uid"));
        Assert.That(cookies[0].Value, Is.EqualTo("42"));
        Assert.That(cookies[0].Domain, Is.EqualTo("tracker.example"));
    }

    [Test]
    public void parse_splits_on_newlines_and_keeps_equals_signs_in_values()
    {
        var cookies = HnrCookieParser.Parse("a=1\r\nb=x=y\nc=", "tracker.example");
        Assert.That(cookies.Count, Is.EqualTo(3));
        Assert.That(cookies[1].Value, Is.EqualTo("x=y"));
        Assert.That(cookies[2].Value, Is.EqualTo(string.Empty));
    }

    [Test]
    public void parse_reads_netscape_cookie_lines()
    {
        var line = ".other.example\tTRUE\t/\tFALSE\t0\tsid\tabc=def";
        var cookies = HnrCookieParser.Parse(line, "tracker.example");
        Assert.That(cookies.Count, Is.EqualTo(1));
        Assert.That(cookies[0].Name, Is.EqualTo("sid"));
        Assert.That(cookies[0].Value, Is.EqualTo("abc=def"));
        Assert.That(cookies[0].Domain, Is.EqualTo("other.example"));
    }

    [Test]
    public void parse_ignores_netscape_lines_with_a_blank_name()
    {
        var line = ".other.example\tTRUE\t/\tFALSE\t0\t \tabc=def";
        Assert.That(HnrCookieParser.Parse(line, "tracker.example"), Is.Empty);
    }

    [Test]
    public void apply_ignores_a_missing_container_or_uri()
    {
        Assert.DoesNotThrow(() => HnrCookieParser.Apply(null, "uid=1", new Uri("https://tracker.example/")));
        Assert.DoesNotThrow(() => HnrCookieParser.Apply(new CookieContainer(), "uid=1", null));
    }

    [Test]
    public void apply_skips_cookies_the_container_rejects()
    {
        var container = new CookieContainer();
        var uri = new Uri("https://tracker.example/hnr");
        var line = ".elsewhere.example\tTRUE\t/\tFALSE\t0\tsid\tabc=def";
        Assert.DoesNotThrow(() => HnrCookieParser.Apply(container, line + "; uid=1", uri));
        Assert.That(container.GetCookies(uri)["sid"], Is.Null);
    }
}
