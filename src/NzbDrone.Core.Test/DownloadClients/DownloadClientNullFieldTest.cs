using System.Net;
using System.Net.Http;
using System.Reflection;
using NUnit.Framework;
using NzbDrone.Core.DownloadClients;
using NzbDrone.Core.DownloadClients.Deluge;
using NzbDrone.Core.DownloadClients.QBitTorrent;
using NzbDrone.Core.DownloadClients.Transmission;
using NzbDrone.Core.Test.TestHelpers;

namespace NzbDrone.Core.Test.DownloadClients;

[TestFixture]
public class DownloadClientNullFieldTest
{
    private static void InjectMockClient(object client, MockHttpMessageHandler handler)
    {
        var field = client.GetType().GetField("_client", BindingFlags.NonPublic | BindingFlags.Instance);
        field.SetValue(client, new HttpClient(handler));
    }

    private static DownloadClientItem QBitItem(string fields)
    {
        using var client = new QBitTorrentClient();
        var handler = new MockHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, "Ok.");
        handler.Enqueue(HttpStatusCode.OK, "[{" + fields + "}]");
        InjectMockClient(client, handler);
        var items = client.GetItems();
        Assert.That(items, Has.Count.EqualTo(1));
        return items[0];
    }

    private static DownloadClientItem TransmissionItem(string fields)
    {
        using var client = new TransmissionClient();
        var handler = new MockHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, "{\"arguments\":{\"torrents\":[{" + fields + "}]},\"result\":\"success\"}");
        InjectMockClient(client, handler);
        var items = client.GetItems();
        Assert.That(items, Has.Count.EqualTo(1));
        return items[0];
    }

    private static DownloadClientItem DelugeItem(string fields)
    {
        using var client = new DelugeClient();
        var handler = new MockHttpMessageHandler();
        handler.Enqueue(HttpStatusCode.OK, "{\"result\":true,\"id\":0}");
        handler.Enqueue(HttpStatusCode.OK, "{\"result\":true,\"id\":1}");
        handler.Enqueue(HttpStatusCode.OK, "{\"result\":{\"torrents\":{\"abc123\":{" + fields + "}}},\"id\":2}");
        InjectMockClient(client, handler);
        var items = client.GetItems();
        Assert.That(items, Has.Count.EqualTo(1));
        return items[0];
    }

    [TestCase("\"hash\":null", "")]
    [TestCase("", "")]
    [TestCase("\"hash\":\"abc123\"", "abc123")]
    public void QBitTorrent_hash_null_or_missing_maps_to_empty(string fields, string expected)
    {
        var item = QBitItem(fields);
        Assert.That(item.InfoHash, Is.EqualTo(expected));
        Assert.That(item.DownloadId, Is.EqualTo(expected));
    }

    [TestCase("\"name\":null", "")]
    [TestCase("", "")]
    [TestCase("\"name\":\"Some Torrent\"", "Some Torrent")]
    public void QBitTorrent_name_null_or_missing_maps_to_empty(string fields, string expected)
    {
        Assert.That(QBitItem(fields).Title, Is.EqualTo(expected));
    }

    [TestCase("\"hashString\":null", "")]
    [TestCase("", "")]
    [TestCase("\"hashString\":\"abc123\"", "abc123")]
    public void Transmission_hash_null_or_missing_maps_to_empty(string fields, string expected)
    {
        Assert.That(TransmissionItem(fields).InfoHash, Is.EqualTo(expected));
    }

    [TestCase("\"name\":null", "")]
    [TestCase("", "")]
    [TestCase("\"name\":\"Some Torrent\"", "Some Torrent")]
    public void Transmission_name_null_or_missing_maps_to_empty(string fields, string expected)
    {
        Assert.That(TransmissionItem(fields).Title, Is.EqualTo(expected));
    }

    [TestCase("\"name\":null", "")]
    [TestCase("", "")]
    [TestCase("\"name\":\"Some Torrent\"", "Some Torrent")]
    public void Deluge_name_null_or_missing_maps_to_empty(string fields, string expected)
    {
        Assert.That(DelugeItem(fields).Title, Is.EqualTo(expected));
    }
}
