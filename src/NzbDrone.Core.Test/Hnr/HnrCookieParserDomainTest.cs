using System;
using System.Net;
using NUnit.Framework;
using NzbDrone.Core.Hnr;

namespace NzbDrone.Core.Test.Hnr;

[TestFixture]
public class HnrCookieParserDomainTest
{
    [TestCase("iptorrents.com", "iptorrents.com")]
    [TestCase(".iptorrents.com", "iptorrents.com")]
    public void parse_uses_host_as_domain_without_leading_dot(string host, string expectedDomain)
    {
        var cookies = HnrCookieParser.Parse("uid=123; pass=secret", host);
        Assert.That(cookies.Count, Is.EqualTo(2));
        Assert.That(cookies[0].Domain, Is.EqualTo(expectedDomain));
        Assert.That(cookies[1].Domain, Is.EqualTo(expectedDomain));
    }

    [Test]
    public void apply_adds_cookies_for_request_host()
    {
        var container = new CookieContainer();
        var uri = new Uri("https://www.iptorrents.com/seeding_required.php");
        HnrCookieParser.Apply(container, "uid=123; path=/", uri);
        var cookies = container.GetCookies(uri);
        Assert.That(cookies.Count, Is.EqualTo(1));
        Assert.That(cookies[0].Name, Is.EqualTo("uid"));
        Assert.That(cookies[0].Value, Is.EqualTo("123"));
    }
}
