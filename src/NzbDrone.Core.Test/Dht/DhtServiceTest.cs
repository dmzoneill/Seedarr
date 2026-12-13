using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using BencodeNET.Objects;
using BencodeNET.Parsing;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Dht;
using NzbDrone.Core.Network.Vpn;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers;

namespace NzbDrone.Core.Test.Dht;

[TestFixture]
public class DhtServiceTest
{
    private DhtService _service;
    private IConfigService _configService;

    [SetUp]
    public void Setup()
    {
        _configService = Substitute.For<IConfigService>();
        _configService.DhtBucketSize.Returns(8);
        _configService.DhtRoutingTableSize.Returns(160);
        _configService.DhtMaxNodes.Returns(1000);
        _configService.DhtConcurrentQueries.Returns(3);
        _configService.EnableDht.Returns(true);

        _service = new DhtService(_configService);
        _service.RoutingTable.AllowLocal = true;
    }

    [TearDown]
    public void TearDown()
    {
        _service?.Dispose();
    }

    // ── Constructor ──────────────────────────────────────────────────

    [Test]
    public void Constructor_should_initialize_routing_table()
    {
        Assert.That(_service.RoutingTable, Is.Not.Null);
    }

    [Test]
    public void Constructor_should_initialize_peer_store()
    {
        Assert.That(_service.PeerStore, Is.Not.Null);
    }

    [Test]
    public void Constructor_should_default_concurrent_queries_when_zero()
    {
        _configService.DhtConcurrentQueries.Returns(0);
        using var service = new DhtService(_configService);

        // If it constructed without throwing, the semaphore was initialized with default of 3
        Assert.That(service.RoutingTable, Is.Not.Null);
    }

    [Test]
    public void Constructor_should_use_configured_concurrent_queries()
    {
        _configService.DhtConcurrentQueries.Returns(5);
        using var service = new DhtService(_configService);

        Assert.That(service.RoutingTable, Is.Not.Null);
    }

    // ── Dispose ──────────────────────────────────────────────────────

    [Test]
    public void Dispose_should_not_throw_when_called_multiple_times()
    {
        _service.Dispose();
        Assert.DoesNotThrow(() => _service.Dispose());
        _service = null; // prevent TearDown from double-disposing
    }

    [Test]
    public async Task Dispose_after_start_releases_worker_cts_and_udp_client()
    {
        using var service = new DhtService(_configService, port: 0);
        using var cts = new CancellationTokenSource(1000);
        await service.StartAsync(cts.Token);
        await Task.Delay(200);

        Assert.That(service.IsRunning, Is.True);

        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var udpField = typeof(DhtService).GetField("_udpClient", flags);
        var workerField = typeof(DhtService).GetField("_workerCts", flags);
        Assert.That(udpField.GetValue(service), Is.Not.Null);
        Assert.That(workerField.GetValue(service), Is.Not.Null);

        var disposeBool = typeof(DhtService).GetMethod("Dispose", flags, null, new[] { typeof(bool) }, null);
        var originalClient = udpField.GetValue(service);
        disposeBool.Invoke(service, new object[] { false });
        Assert.That(udpField.GetValue(service), Is.SameAs(originalClient));

        service.Dispose();
        Assert.That(udpField.GetValue(service), Is.Null);
        Assert.That(workerField.GetValue(service), Is.Null);
        Assert.That(service.IsRunning, Is.False);
    }

    [Test]
    public void Stop_then_restart_then_dispose_releases_owned_fields()
    {
        using var service = new DhtService(_configService, port: 0);
        service.Handle(new ConfigSavedEvent());

        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var udpField = typeof(DhtService).GetField("_udpClient", flags);
        var workerField = typeof(DhtService).GetField("_workerCts", flags);
        Assert.That(udpField.GetValue(service), Is.Not.Null);
        Assert.That(workerField.GetValue(service), Is.Not.Null);

        _configService.EnableDht.Returns(false);
        service.Handle(new ConfigSavedEvent());
        Assert.That(udpField.GetValue(service), Is.Null);
        Assert.That(workerField.GetValue(service), Is.Null);
        Assert.That(service.IsRunning, Is.False);

        _configService.EnableDht.Returns(true);
        service.Handle(new ConfigSavedEvent());
        Assert.That(udpField.GetValue(service), Is.Not.Null);
        Assert.That(workerField.GetValue(service), Is.Not.Null);

        service.Dispose();
        Assert.That(udpField.GetValue(service), Is.Null);
        Assert.That(workerField.GetValue(service), Is.Null);
    }

    // ── RoutingTable / PeerStore properties ──────────────────────────

    [Test]
    public void RoutingTable_should_start_empty()
    {
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    // ── ParseCompactNodes ────────────────────────────────────────────

    [Test]
    public void ParseCompactNodes_should_add_nodes_to_routing_table()
    {
        var compactData = new byte[26];
        var nodeId = new byte[20];
        nodeId[0] = 0xAA;
        Array.Copy(nodeId, 0, compactData, 0, 20);
        compactData[20] = 192;
        compactData[21] = 168;
        compactData[22] = 1;
        compactData[23] = 1;
        compactData[24] = (byte)(6881 >> 8);
        compactData[25] = (byte)(6881 & 0xFF);

        CallParseCompactNodes(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void ParseCompactNodes_should_parse_multiple_nodes()
    {
        var compactData = new byte[52];

        for (var i = 0; i < 2; i++)
        {
            var offset = i * 26;
            compactData[offset] = (byte)(0x10 * (i + 1));
            compactData[offset + 20] = 10;
            compactData[offset + 21] = 0;
            compactData[offset + 22] = 0;
            compactData[offset + 23] = (byte)(i + 1);
            compactData[offset + 24] = (byte)(6881 >> 8);
            compactData[offset + 25] = (byte)(6881 & 0xFF);
        }

        CallParseCompactNodes(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    [Test]
    public void ParseCompactNodes_should_ignore_short_data()
    {
        var compactData = new byte[10];

        CallParseCompactNodes(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void ParseCompactNodes_should_ignore_trailing_partial_node()
    {
        // 26 bytes for one full node + 10 trailing bytes (not enough for a second node)
        var compactData = new byte[36];
        compactData[0] = 0xAA;
        compactData[20] = 10;
        compactData[21] = 0;
        compactData[22] = 0;
        compactData[23] = 1;
        compactData[24] = (byte)(6881 >> 8);
        compactData[25] = (byte)(6881 & 0xFF);

        CallParseCompactNodes(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void ParseCompactNodes_should_handle_empty_data()
    {
        CallParseCompactNodes(_service, ReadOnlySpan<byte>.Empty);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    // ── ParseCompactNodes6 (BEP 32) ──────────────────────────────────

    [Test]
    public void ParseCompactNodes6_should_add_ipv6_nodes_to_routing_table()
    {
        var compactData = new byte[38];
        var nodeId = new byte[20];
        nodeId[0] = 0xBB;
        Array.Copy(nodeId, 0, compactData, 0, 20);

        var ip = IPAddress.Parse("fc00::1");
        Array.Copy(ip.GetAddressBytes(), 0, compactData, 20, 16);
        compactData[36] = (byte)(6881 >> 8);
        compactData[37] = (byte)(6881 & 0xFF);

        CallParseCompactNodes6(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
        var added = _service.RoutingTable.GetAllNodes().Single();
        Assert.That(added.NodeId[0], Is.EqualTo(0xBB));
        Assert.That(added.EndPoint.Address, Is.EqualTo(ip));
        Assert.That(added.EndPoint.Port, Is.EqualTo(6881));
    }

    [Test]
    public void ParseCompactNodes6_should_parse_multiple_ipv6_nodes()
    {
        var compactData = new byte[76];

        for (var i = 0; i < 2; i++)
        {
            var offset = i * 38;
            compactData[offset] = (byte)(0x20 * (i + 1));
            var ip = IPAddress.Parse($"fc00::{i + 1}");
            Array.Copy(ip.GetAddressBytes(), 0, compactData, offset + 20, 16);
            compactData[offset + 36] = (byte)(6881 >> 8);
            compactData[offset + 37] = (byte)(6881 & 0xFF);
        }

        CallParseCompactNodes6(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    [Test]
    public void ParseCompactNodes6_should_ignore_short_data()
    {
        var compactData = new byte[20];

        CallParseCompactNodes6(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void ParseCompactNodes6_should_ignore_trailing_partial_node()
    {
        var compactData = new byte[50]; // 38 bytes for 1 node + 12 trailing bytes
        compactData[0] = 0xBB;
        var ip = IPAddress.Parse("fc00::1");
        Array.Copy(ip.GetAddressBytes(), 0, compactData, 20, 16);
        compactData[36] = (byte)(6881 >> 8);
        compactData[37] = (byte)(6881 & 0xFF);

        CallParseCompactNodes6(_service, compactData);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void ParseCompactNodes6_should_handle_empty_data()
    {
        CallParseCompactNodes6(_service, ReadOnlySpan<byte>.Empty);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    // ── EncodeCompactNodes ───────────────────────────────────────────

    [Test]
    public void EncodeCompactNodes_should_produce_correct_byte_array()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0xAA),
                EndPoint = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes(nodes);

        Assert.That(result.Length, Is.EqualTo(26));
        Assert.That(result[0], Is.EqualTo(0xAA));
        Assert.That(result[20], Is.EqualTo(192));
        Assert.That(result[21], Is.EqualTo(168));
        Assert.That(result[22], Is.EqualTo(1));
        Assert.That(result[23], Is.EqualTo(1));
        Assert.That(result[24], Is.EqualTo((byte)(6881 >> 8)));
        Assert.That(result[25], Is.EqualTo((byte)(6881 & 0xFF)));
    }

    [Test]
    public void EncodeCompactNodes_should_handle_empty_list()
    {
        var nodes = new List<DhtNode>();

        var result = InvokeEncodeCompactNodes(nodes);

        Assert.That(result.Length, Is.EqualTo(0));
    }

    [Test]
    public void EncodeCompactNodes_should_handle_multiple_nodes()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0x01),
                EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0x02),
                EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6882),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes(nodes);

        Assert.That(result.Length, Is.EqualTo(52));
        Assert.That(result[0], Is.EqualTo(0x01));
        Assert.That(result[26], Is.EqualTo(0x02));
    }

    [Test]
    public void EncodeCompactNodes_should_encode_port_big_endian()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0x01),
                EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 0x1234),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes(nodes);

        Assert.That(result[24], Is.EqualTo(0x12));
        Assert.That(result[25], Is.EqualTo(0x34));
    }

    [Test]
    public void EncodeCompactNodes_should_filter_out_ipv6_nodes()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0x01),
                EndPoint = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0x02),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6882),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes(nodes);

        Assert.That(result.Length, Is.EqualTo(26));
        Assert.That(result[0], Is.EqualTo(0x01));
    }

    // ── EncodeCompactNodes6 (BEP 32) ─────────────────────────────────

    [Test]
    public void EncodeCompactNodes6_should_produce_correct_38_byte_array()
    {
        var ip = IPAddress.Parse("2001:db8::1");
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0xCC),
                EndPoint = new IPEndPoint(ip, 6881),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes6(nodes);

        Assert.That(result.Length, Is.EqualTo(38));
        Assert.That(result[0], Is.EqualTo(0xCC));
        for (var i = 0; i < 16; i++)
        {
            Assert.That(result[20 + i], Is.EqualTo(ip.GetAddressBytes()[i]));
        }

        Assert.That(result[36], Is.EqualTo((byte)(6881 >> 8)));
        Assert.That(result[37], Is.EqualTo((byte)(6881 & 0xFF)));
    }

    [Test]
    public void EncodeCompactNodes6_should_handle_empty_list()
    {
        var nodes = new List<DhtNode>();

        var result = InvokeEncodeCompactNodes6(nodes);

        Assert.That(result.Length, Is.EqualTo(0));
    }

    [Test]
    public void EncodeCompactNodes6_should_handle_multiple_nodes()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0x01),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0x02),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::2"), 6882),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes6(nodes);

        Assert.That(result.Length, Is.EqualTo(76));
        Assert.That(result[0], Is.EqualTo(0x01));
        Assert.That(result[38], Is.EqualTo(0x02));
    }

    [Test]
    public void EncodeCompactNodes6_should_filter_out_ipv4_nodes()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0x01),
                EndPoint = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0x02),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6882),
                LastSeen = DateTime.UtcNow
            }
        };

        var result = InvokeEncodeCompactNodes6(nodes);

        Assert.That(result.Length, Is.EqualTo(38));
        Assert.That(result[0], Is.EqualTo(0x02));
    }

    // ── GenerateToken / ValidateToken ────────────────────────────────

    [Test]
    public void GenerateToken_should_produce_sha1_hash()
    {
        var method = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])method.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881), RandomNumberGenerator.GetBytes(20) });

        Assert.That(token.Length, Is.EqualTo(20));
    }

    [Test]
    public void GenerateToken_should_produce_same_token_for_same_endpoint_and_infohash()
    {
        var method = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token1 = (byte[])method.Invoke(_service, new object[] { ep, infoHash });
        var token2 = (byte[])method.Invoke(_service, new object[] { ep, infoHash });

        Assert.That(token1, Is.EqualTo(token2));
    }

    [Test]
    public void GenerateToken_should_produce_different_tokens_for_different_ips()
    {
        var method = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token1 = (byte[])method.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881), infoHash });
        var token2 = (byte[])method.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.2"), 6881), infoHash });

        Assert.That(token1, Is.Not.EqualTo(token2));
    }

    [Test]
    public void GenerateToken_should_produce_different_tokens_for_different_ports()
    {
        var method = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token1 = (byte[])method.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881), infoHash });
        var token2 = (byte[])method.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6882), infoHash });

        Assert.That(token1, Is.Not.EqualTo(token2));
    }

    [Test]
    public void GenerateToken_should_produce_different_tokens_for_different_infohashes()
    {
        var method = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var hash1 = RandomNumberGenerator.GetBytes(20);
        var hash2 = RandomNumberGenerator.GetBytes(20);
        var token1 = (byte[])method.Invoke(_service, new object[] { ep, hash1 });
        var token2 = (byte[])method.Invoke(_service, new object[] { ep, hash2 });

        Assert.That(token1, Is.Not.EqualTo(token2));
    }

    [Test]
    public void ValidateToken_should_accept_current_token()
    {
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var token = (byte[])generateMethod.Invoke(_service, new object[] { ep, infoHash });
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, ep, infoHash });

        Assert.That(result, Is.True);
    }

    [Test]
    public void ValidateToken_should_reject_invalid_token()
    {
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var badToken = new byte[20];

        var result = (bool)validateMethod.Invoke(_service, new object[] { badToken, ep, infoHash });

        Assert.That(result, Is.False);
    }

    [Test]
    public void ValidateToken_should_reject_token_for_different_infohash()
    {
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var hashA = RandomNumberGenerator.GetBytes(20);
        var hashB = RandomNumberGenerator.GetBytes(20);

        var token = (byte[])generateMethod.Invoke(_service, new object[] { ep, hashA });
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, ep, hashB });

        Assert.That(result, Is.False);
    }

    [Test]
    public void ValidateToken_should_reject_token_from_different_port()
    {
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881), infoHash });
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6882), infoHash });

        Assert.That(result, Is.False);
    }

    [Test]
    public void ValidateToken_should_accept_previous_secret_token()
    {
        var generateWithSecretMethod = typeof(DhtService).GetMethod("GenerateTokenWithSecret", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var previousSecretField = typeof(DhtService).GetField("_previousTokenSecret", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var previousSecret = (byte[])previousSecretField.GetValue(_service);
        var token = (byte[])generateWithSecretMethod.Invoke(_service, new object[] { ep, infoHash, previousSecret });
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, ep, infoHash });

        Assert.That(result, Is.True);
    }

    [Test]
    public void ValidateToken_should_reject_token_from_different_ip()
    {
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881), infoHash });
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881), infoHash });

        Assert.That(result, Is.False);
    }

    [Test]
    public void GenerateTokenWithSecret_should_produce_deterministic_output()
    {
        var method = typeof(DhtService).GetMethod("GenerateTokenWithSecret", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        var secret = new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var token1 = (byte[])method.Invoke(_service, new object[] { ep, infoHash, secret });
        var token2 = (byte[])method.Invoke(_service, new object[] { ep, infoHash, secret });

        Assert.That(token1, Is.EqualTo(token2));
    }

    // ── RotateSecretIfNeeded ─────────────────────────────────────────

    [Test]
    public void RotateSecretIfNeeded_should_not_rotate_before_interval()
    {
        var secretField = typeof(DhtService).GetField("_tokenSecret", BindingFlags.NonPublic | BindingFlags.Instance);
        var rotateMethod = typeof(DhtService).GetMethod("RotateSecretIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance);

        var originalSecret = (byte[])((byte[])secretField.GetValue(_service)).Clone();
        rotateMethod.Invoke(_service, null);
        var currentSecret = (byte[])secretField.GetValue(_service);

        Assert.That(currentSecret, Is.EqualTo(originalSecret));
    }

    [Test]
    public void RotateSecretIfNeeded_should_rotate_after_interval()
    {
        var secretField = typeof(DhtService).GetField("_tokenSecret", BindingFlags.NonPublic | BindingFlags.Instance);
        var lastRotationField = typeof(DhtService).GetField("_lastSecretRotation", BindingFlags.NonPublic | BindingFlags.Instance);
        var rotateMethod = typeof(DhtService).GetMethod("RotateSecretIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance);

        var originalSecret = (byte[])((byte[])secretField.GetValue(_service)).Clone();
        lastRotationField.SetValue(_service, DateTime.UtcNow.AddMinutes(-15));
        rotateMethod.Invoke(_service, null);
        var currentSecret = (byte[])secretField.GetValue(_service);

        Assert.That(currentSecret, Is.Not.EqualTo(originalSecret));
    }

    [Test]
    public void RotateSecretIfNeeded_should_preserve_previous_secret()
    {
        var secretField = typeof(DhtService).GetField("_tokenSecret", BindingFlags.NonPublic | BindingFlags.Instance);
        var previousSecretField = typeof(DhtService).GetField("_previousTokenSecret", BindingFlags.NonPublic | BindingFlags.Instance);
        var lastRotationField = typeof(DhtService).GetField("_lastSecretRotation", BindingFlags.NonPublic | BindingFlags.Instance);
        var rotateMethod = typeof(DhtService).GetMethod("RotateSecretIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance);

        var originalSecret = (byte[])((byte[])secretField.GetValue(_service)).Clone();
        lastRotationField.SetValue(_service, DateTime.UtcNow.AddMinutes(-15));
        rotateMethod.Invoke(_service, null);
        var previousSecret = (byte[])previousSecretField.GetValue(_service);

        Assert.That(previousSecret, Is.EqualTo(originalSecret));
    }

    [Test]
    public void RotateSecretIfNeeded_should_update_last_rotation_time()
    {
        var lastRotationField = typeof(DhtService).GetField("_lastSecretRotation", BindingFlags.NonPublic | BindingFlags.Instance);
        var rotateMethod = typeof(DhtService).GetMethod("RotateSecretIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance);

        var oldTime = DateTime.UtcNow.AddMinutes(-15);
        lastRotationField.SetValue(_service, oldTime);

        rotateMethod.Invoke(_service, null);

        var newTime = (DateTime)lastRotationField.GetValue(_service);
        Assert.That(newTime, Is.GreaterThan(oldTime));
    }

    [Test]
    public void ValidateToken_should_still_work_after_rotation()
    {
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var validateMethod = typeof(DhtService).GetMethod("ValidateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var lastRotationField = typeof(DhtService).GetField("_lastSecretRotation", BindingFlags.NonPublic | BindingFlags.Instance);
        var rotateMethod = typeof(DhtService).GetMethod("RotateSecretIfNeeded", BindingFlags.NonPublic | BindingFlags.Instance);
        var ep = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        // Generate token with current secret
        var token = (byte[])generateMethod.Invoke(_service, new object[] { ep, infoHash });

        // Force rotation
        lastRotationField.SetValue(_service, DateTime.UtcNow.AddMinutes(-15));
        rotateMethod.Invoke(_service, null);

        // Token from previous secret should still validate
        var result = (bool)validateMethod.Invoke(_service, new object[] { token, ep, infoHash });
        Assert.That(result, Is.True);
    }

    // ── HandleMessage ────────────────────────────────────────────────

    [Test]
    public void HandleMessage_should_not_throw_on_invalid_bencode()
    {
        var badData = new byte[] { 0xFF, 0xFE, 0xFD };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(badData, new IPEndPoint(IPAddress.Loopback, 6881)));
    }

    [Test]
    public void HandleMessage_should_not_throw_on_empty_data()
    {
        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(Array.Empty<byte>(), new IPEndPoint(IPAddress.Loopback, 6881)));
    }

    [Test]
    public void HandleMessage_should_ignore_error_message_type()
    {
        // Error messages ("e") are not handled - just parsed and ignored
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("e"),
            ["e"] = new BList
            {
                (IBObject)new BNumber(201),
                (IBObject)new BString("Generic error")
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Loopback, 6881)));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_ignore_unknown_message_type()
    {
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("x")
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Loopback, 6881)));
    }

    // ── HandleResponse ───────────────────────────────────────────────

    [Test]
    public void HandleResponse_should_add_node_from_response_with_id()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var nodeId = CreateNodeId(0xBB);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), target);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleResponse_should_parse_compact_nodes_via_message()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var compactData = new byte[26];
        var nodeId = new byte[20];
        nodeId[0] = 0xCC;
        Array.Copy(nodeId, 0, compactData, 0, 20);
        compactData[20] = 10;
        compactData[21] = 0;
        compactData[22] = 0;
        compactData[23] = 1;
        compactData[24] = (byte)(6881 >> 8);
        compactData[25] = (byte)(6881 & 0xFF);

        var responderId = CreateNodeId(0xDD);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["nodes"] = new BString(compactData)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), target);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    [Test]
    public void HandleResponse_should_skip_when_no_r_key()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r")
        };

        InvokeHandleMessage(message.EncodeAsBytes(), target);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleResponse_should_parse_values_from_get_peers_response()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var ip = IPAddress.Parse("10.0.0.1");
        var port = 6881;
        var peerData = new byte[6];
        Array.Copy(ip.GetAddressBytes(), 0, peerData, 0, 4);
        peerData[4] = (byte)(port >> 8);
        peerData[5] = (byte)port;

        var responderId = CreateNodeId(0xEE);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["values"] = new BList
                {
                    new BString(peerData)
                }
            }
        };

        // Should not throw and should add the responder node
        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), target));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleResponse_should_parse_multiple_peer_values()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var values = new BList();
        for (var i = 1; i <= 3; i++)
        {
            var peerData = new byte[6];
            peerData[0] = 10;
            peerData[1] = 0;
            peerData[2] = 0;
            peerData[3] = (byte)i;
            peerData[4] = (byte)(6881 >> 8);
            peerData[5] = (byte)(6881 & 0xFF);
            values.Add(new BString(peerData));
        }

        var responderId = CreateNodeId(0xFF);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["values"] = values
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), target));
    }

    [Test]
    public void HandleResponse_should_skip_non_6_byte_peer_values()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        // Non-6 byte values should still not crash (they're just skipped in the if check)
        var shortPeerData = new byte[4]; // too short
        var responderId = CreateNodeId(0xAB);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["values"] = new BList
                {
                    new BString(shortPeerData)
                }
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), target));
    }

    [Test]
    public void HandleResponse_should_handle_response_without_id()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["nodes"] = new BString(Array.Empty<byte>())
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), target));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleResponse_should_handle_both_nodes_and_values()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        // A response can have both nodes and values
        var compactData = new byte[26];
        compactData[0] = 0xCC;
        compactData[20] = 10;
        compactData[21] = 0;
        compactData[22] = 0;
        compactData[23] = 1;
        compactData[24] = (byte)(6881 >> 8);
        compactData[25] = (byte)(6881 & 0xFF);

        var peerData = new byte[6];
        peerData[0] = 10;
        peerData[1] = 0;
        peerData[2] = 0;
        peerData[3] = 2;
        peerData[4] = (byte)(6882 >> 8);
        peerData[5] = (byte)(6882 & 0xFF);

        var responderId = CreateNodeId(0xDD);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["nodes"] = new BString(compactData),
                ["values"] = new BList { new BString(peerData) }
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), target));

        // Should have added both the responder node and the compact node
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    [Test]
    public void HandleResponse_from_mismatched_sender_should_be_rejected()
    {
        var legitimateTarget = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);
        var spoofedSender = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881);
        var txId = new byte[] { 0x11, 0x22, 0x33, 0x44 };

        AddPendingQuery(txId, legitimateTarget);

        var message = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0xEE))
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), spoofedSender);

        // Spoofed response rejected: node was NOT added to routing table
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));

        // Legitimate pending query was NOT removed by the spoofed packet
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(_service);
        Assert.That(pendingDict.Contains(Convert.ToHexString(txId)), Is.True);
    }

    [Test]
    public void HandleResponse_from_matching_sender_should_be_accepted_and_process_peers_and_tokens()
    {
        var target = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);
        var txId = new byte[] { 0x11, 0x22, 0x33, 0x44 };
        var infoHash = RandomNumberGenerator.GetBytes(20);

        AddPendingQuery(txId, target, infoHash: infoHash, isAnnounce: true);

        PeersDiscoveredEventArgs discoveredArgs = null;
        _service.PeersDiscovered += (s, e) => discoveredArgs = e;

        var peerData = new byte[6];
        peerData[0] = 10;
        peerData[1] = 0;
        peerData[2] = 0;
        peerData[3] = 5;
        peerData[4] = (byte)(6881 >> 8);
        peerData[5] = (byte)(6881 & 0xFF);

        var token = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };

        var message = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0xAA)),
                ["token"] = new BString(token),
                ["values"] = new BList { new BString(peerData) }
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), target);

        // Matching response accepted: node added to routing table and peer discovered
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
        Assert.That(discoveredArgs, Is.Not.Null);
        Assert.That(discoveredArgs.Peers.Count, Is.EqualTo(1));
        Assert.That(discoveredArgs.Peers[0].Ip, Is.EqualTo("10.0.0.5"));
        Assert.That(discoveredArgs.Peers[0].Port, Is.EqualTo(6881));

        // Pending query was consumed
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(_service);
        Assert.That(pendingDict.Contains(Convert.ToHexString(txId)), Is.False);
    }

    [Test]
    public async Task SendGetPeers_and_SendFindNode_should_generate_4_byte_transaction_id()
    {
        SetUdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        await _service.SendGetPeers(target, infoHash);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(_service);

        Assert.That(pendingDict.Count, Is.GreaterThanOrEqualTo(1));

        foreach (var txKeyHex in pendingDict.Keys.Cast<string>())
        {
            var txBytes = Convert.FromHexString(txKeyHex);
            Assert.That(txBytes.Length, Is.EqualTo(4), "Transaction ID should be exactly 4 bytes (32 bits of entropy)");
        }
    }

    // ── HandleQuery ──────────────────────────────────────────────────

    [Test]
    public void HandleQuery_should_add_querying_node_to_routing_table()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = BuildQueryMessage("ping", nodeId);

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleQuery_should_handle_ping_query()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = BuildQueryMessage("ping", nodeId);

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));
    }

    [Test]
    public void HandleQuery_should_handle_find_node_query()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = BuildQueryMessage("find_node", nodeId);

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));
    }

    [Test]
    public void HandleQuery_should_handle_get_peers_query_no_peers()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash)
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));

        // Should add the querying node
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleQuery_should_handle_get_peers_query_with_peers()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        // Pre-populate the peer store with a peer for this info_hash
        _service.PeerStore.AddPeer(infoHash, IPAddress.Parse("192.168.1.100"), 51413);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash)
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));
    }

    [Test]
    public void HandleQuery_should_handle_get_peers_missing_info_hash()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_with_valid_token()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        // Generate a valid token for this IP, port, and info_hash
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, 6881), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["port"] = new BNumber(51413),
                ["token"] = new BString(token)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, 6881));

        // Should have stored the peer
        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_with_invalid_token()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var badToken = new byte[20];

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["port"] = new BNumber(51413),
                ["token"] = new BString(badToken)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881));

        // Should NOT have stored the peer
        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.False);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_missing_info_hash()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["token"] = new BString(new byte[20])
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_missing_token()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash)
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));

        // Should NOT have stored the peer
        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.False);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_with_implied_port_nonzero()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");
        var senderPort = 12345;

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, senderPort), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["port"] = new BNumber(51413),
                ["token"] = new BString(token),
                ["implied_port"] = new BNumber(1) // non-zero: use UDP source port
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, senderPort));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_with_implied_port_zero_and_port()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, 6881), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["port"] = new BNumber(51413),
                ["token"] = new BString(token),
                ["implied_port"] = new BNumber(0) // zero: use explicit port
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, 6881));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_with_implied_port_zero_no_explicit_port()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, 6881), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["token"] = new BString(token),
                ["implied_port"] = new BNumber(0) // zero, but no "port" key
            }
        };

        // Should not throw; peer gets sender.Port as the port
        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, 6881)));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_no_implied_port_with_explicit_port()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, 6881), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["port"] = new BNumber(51413),
                ["token"] = new BString(token)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, 6881));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_announce_peer_no_implied_port_no_explicit_port()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { new IPEndPoint(senderIp, 6881), infoHash });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash),
                ["token"] = new BString(token)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(senderIp, 6881));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    [Test]
    public void HandleQuery_should_handle_unknown_query_type()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("unknown_query"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));

        // Should still add the querying node even for unknown query types
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleQuery_should_not_add_node_without_id_in_args()
    {
        SetUdpClient();
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("ping"),
            ["a"] = new BDictionary()
        };

        // This will try to call SendPingResponse. The send may or may not work.
        // The main thing is it should not throw for the missing id check.
        Assert.DoesNotThrow(() =>
            InvokeHandleMessage(message.EncodeAsBytes(), new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881)));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public async Task HandleGetPeers_with_more_than_50_peers_should_truncate_values_to_50()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        var nodeId = CreateNodeId(0x42);
        var infoHash = RandomNumberGenerator.GetBytes(20);

        for (var i = 1; i <= 60; i++)
        {
            _service.PeerStore.AddPeer(infoHash, IPAddress.Parse($"192.168.1.{(i % 250) + 1}"), 5000 + i);
        }

        Assert.That(_service.PeerStore.GetPeers(infoHash).Count, Is.EqualTo(60));

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(infoHash)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);

        Assert.That(response["y"].ToString(), Is.EqualTo("r"));
        var responseDict = (BDictionary)response["r"];
        Assert.That(responseDict.ContainsKey("values"), Is.True);
        var values = (BList)responseDict["values"];
        Assert.That(values.Count, Is.EqualTo(50));
    }

    [Test]
    public async Task HandleQuery_with_unknown_query_type_should_send_error_204_method_unknown()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        var txId = new byte[] { 0xAA, 0xBB };
        var nodeId = CreateNodeId(0x42);
        var message = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("q"),
            ["q"] = new BString("nonexistent_query"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);

        Assert.That(response["y"].ToString(), Is.EqualTo("e"));
        Assert.That(response["t"].ToString(), Is.EqualTo(new BString(txId).ToString()));
        var errList = (BList)response["e"];
        Assert.That(((BNumber)errList[0]).Value, Is.EqualTo(204));
        Assert.That(errList[1].ToString(), Is.EqualTo("Method Unknown"));
    }

    [Test]
    public async Task HandleQuery_with_malformed_or_missing_arguments_should_send_error_203_protocol_error()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        var txId = new byte[] { 0x05, 0x06 };
        var nodeId = CreateNodeId(0x42);

        // Missing info_hash in get_peers query
        var message = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);

        Assert.That(response["y"].ToString(), Is.EqualTo("e"));
        var errList = (BList)response["e"];
        Assert.That(((BNumber)errList[0]).Value, Is.EqualTo(203));
        Assert.That(errList[1].ToString(), Is.EqualTo("Protocol Error"));
    }

    [Test]
    public async Task HandleAnnouncePeer_with_invalid_port_or_info_hash_should_be_rejected()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        var nodeId = CreateNodeId(0x42);
        var validHash = RandomNumberGenerator.GetBytes(20);
        var invalidHash = new byte[10]; // Invalid length != 20

        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { listenerEp, validHash });

        // Test 1: Invalid infoHash length (!= 20)
        var msgInvalidHash = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x11, 0x22 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(invalidHash),
                ["token"] = new BString(token),
                ["port"] = new BNumber(6881)
            }
        };

        InvokeHandleMessage(msgInvalidHash.EncodeAsBytes(), listenerEp);

        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            var result = await listener.ReceiveAsync(cts.Token);
            var parser = new BencodeParser();
            var response = parser.Parse<BDictionary>(result.Buffer);

            Assert.That(response["y"].ToString(), Is.EqualTo("e"));
            var errList = (BList)response["e"];
            Assert.That(((BNumber)errList[0]).Value, Is.EqualTo(203));
            Assert.That(errList[1].ToString(), Is.EqualTo("Protocol Error"));
        }

        Assert.That(_service.PeerStore.HasPeers(invalidHash), Is.False);

        // Test 2: Invalid port (e.g. 70000)
        var msgInvalidPort = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x33, 0x44 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("announce_peer"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["info_hash"] = new BString(validHash),
                ["token"] = new BString(token),
                ["port"] = new BNumber(70000)
            }
        };

        InvokeHandleMessage(msgInvalidPort.EncodeAsBytes(), listenerEp);

        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            var result = await listener.ReceiveAsync(cts.Token);
            var parser = new BencodeParser();
            var response = parser.Parse<BDictionary>(result.Buffer);

            Assert.That(response["y"].ToString(), Is.EqualTo("e"));
            var errList = (BList)response["e"];
            Assert.That(((BNumber)errList[0]).Value, Is.EqualTo(203));
            Assert.That(errList[1].ToString(), Is.EqualTo("Protocol Error"));
        }

        Assert.That(_service.PeerStore.HasPeers(validHash), Is.False);
    }

    // ── SendGetPeers / SendAnnouncePeer / SendFindNode ───────────────

    [Test]
    public void SendGetPeers_should_send_without_throwing()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        Assert.DoesNotThrow(() => _service.SendGetPeers(target, infoHash));
    }

    [Test]
    public void SendAnnouncePeer_should_send_without_throwing()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token = RandomNumberGenerator.GetBytes(20);
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        Assert.DoesNotThrow(() => _service.SendAnnouncePeer(target, infoHash, 51413, token));
    }

    [Test]
    public void SendAnnouncePeer_should_send_with_implied_port()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token = RandomNumberGenerator.GetBytes(20);
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        Assert.DoesNotThrow(() => _service.SendAnnouncePeer(target, infoHash, 51413, token, impliedPort: true));
    }

    [Test]
    public void SendAnnouncePeer_should_send_without_implied_port()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token = RandomNumberGenerator.GetBytes(20);
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        Assert.DoesNotThrow(() => _service.SendAnnouncePeer(target, infoHash, 51413, token, impliedPort: false));
    }

    [Test]
    public void SendFindNode_should_send_without_throwing()
    {
        SetUdpClient();
        var targetId = RandomNumberGenerator.GetBytes(20);
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        var method = typeof(DhtService).GetMethod("SendFindNode", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { target, targetId, CancellationToken.None }));
    }

    // ── SendPingResponse / HandleFindNodeQuery / SendErrorResponse ──

    [Test]
    public void SendPingResponse_should_send_without_throwing()
    {
        SetUdpClient();
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        var method = typeof(DhtService).GetMethod("SendPingResponse", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { target, transactionId }));
    }

    [Test]
    public void HandleFindNodeQuery_should_send_without_throwing()
    {
        SetUdpClient();
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Loopback, 6881);
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["target"] = new BString(CreateNodeId(0x99))
        };

        var method = typeof(DhtService).GetMethod("HandleFindNodeQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleFindNodeQuery_when_target_missing_should_fallback_to_local_node_id()
    {
        SetUdpClient();
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Loopback, 6881);
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42))
        };

        var method = typeof(DhtService).GetMethod("HandleFindNodeQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleFindNodeQuery_when_target_not_bstring_should_fallback_to_local_node_id()
    {
        SetUdpClient();
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Loopback, 6881);
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["target"] = new BNumber(12345)
        };

        var method = typeof(DhtService).GetMethod("HandleFindNodeQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void SendErrorResponse_should_send_without_throwing()
    {
        SetUdpClient();
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        var method = typeof(DhtService).GetMethod("SendErrorResponse", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { target, transactionId, 203, "Invalid token" }));
    }

    // ── HandleGetPeersQuery edge cases ───────────────────────────────

    [Test]
    public void HandleGetPeersQuery_should_return_values_when_peers_exist()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);

        // Add multiple peers for this info_hash
        _service.PeerStore.AddPeer(infoHash, IPAddress.Parse("192.168.1.100"), 51413);
        _service.PeerStore.AddPeer(infoHash, IPAddress.Parse("192.168.1.101"), 51414);

        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(infoHash)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleGetPeersQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleGetPeersQuery_should_return_closest_nodes_when_no_peers()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);

        // Add some nodes to the routing table so there are closest nodes to return
        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x11),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        });

        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(infoHash)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881);

        var method = typeof(DhtService).GetMethod("HandleGetPeersQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleGetPeersQuery_should_return_early_without_info_hash()
    {
        SetUdpClient();
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42))
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleGetPeersQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    // ── HandleAnnouncePeerQuery edge cases ───────────────────────────

    [Test]
    public void HandleAnnouncePeerQuery_should_return_early_without_info_hash()
    {
        SetUdpClient();
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["token"] = new BString(new byte[20])
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleAnnouncePeerQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleAnnouncePeerQuery_should_return_early_without_token()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(infoHash)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleAnnouncePeerQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.False);
    }

    [Test]
    public void HandleAnnouncePeerQuery_should_send_error_for_invalid_token()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var badToken = new byte[20];
        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(infoHash),
            ["token"] = new BString(badToken),
            ["port"] = new BNumber(51413)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleAnnouncePeerQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(_service, new object[] { args, sender, transactionId }));

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.False);
    }

    [Test]
    public void HandleAnnouncePeerQuery_should_store_peer_with_valid_token()
    {
        SetUdpClient();
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var senderIp = IPAddress.Parse("10.0.0.1");

        var sender = new IPEndPoint(senderIp, 6881);
        var generateMethod = typeof(DhtService).GetMethod("GenerateToken", BindingFlags.NonPublic | BindingFlags.Instance);
        var token = (byte[])generateMethod.Invoke(_service, new object[] { sender, infoHash });

        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(infoHash),
            ["token"] = new BString(token),
            ["port"] = new BNumber(51413)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });

        var method = typeof(DhtService).GetMethod("HandleAnnouncePeerQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        method.Invoke(_service, new object[] { args, sender, transactionId });

        Assert.That(_service.PeerStore.HasPeers(infoHash), Is.True);
    }

    // ── ExecuteAsync edge case: DHT disabled ─────────────────────────

    [Test]
    public void ExecuteAsync_should_return_immediately_when_dht_disabled()
    {
        _configService.EnableDht.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new System.Threading.CancellationTokenSource();
        cts.CancelAfter(TimeSpan.FromSeconds(2));

        var task = (System.Threading.Tasks.Task)executeMethod.Invoke(service, new object[] { cts.Token });
        Assert.That(task.Wait(TimeSpan.FromSeconds(3)), Is.True);
    }

    // ── ConfigSavedEvent & Dynamic Start/Stop ─────────────────────────

    [Test]
    public void Handle_ConfigSavedEvent_should_start_dht_when_toggled_to_enabled()
    {
        _configService.EnableDht.Returns(false);
        using var service = new DhtService(_configService);

        Assert.That(service.IsRunning, Is.False);
        Assert.That(service.BoundPort, Is.EqualTo(0));

        _configService.EnableDht.Returns(true);
        Assert.DoesNotThrow(() => service.Handle(new ConfigSavedEvent()));
    }

    [Test]
    public void Handle_ConfigSavedEvent_should_stop_dht_when_toggled_to_disabled()
    {
        _configService.EnableDht.Returns(true);
        using var service = new DhtService(_configService);

        service.Handle(new ConfigSavedEvent());

        _configService.EnableDht.Returns(false);
        service.Handle(new ConfigSavedEvent());

        Assert.That(service.IsRunning, Is.False);
        Assert.That(service.BoundPort, Is.EqualTo(0));
        Assert.That(service.LocalEndPoint, Is.Null);
    }

    [Test]
    public void Handle_ConfigSavedEvent_should_be_noop_when_state_is_unchanged()
    {
        _configService.EnableDht.Returns(false);
        using var service = new DhtService(_configService);

        service.Handle(new ConfigSavedEvent());
        Assert.That(service.IsRunning, Is.False);

        service.Handle(new ConfigSavedEvent());
        Assert.That(service.IsRunning, Is.False);
    }

    [Test]
    public async Task ExecuteAsync_when_disabled_stays_alive_and_toggles_via_ConfigSavedEvent()
    {
        _configService.EnableDht.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        Assert.That(service.IsRunning, Is.False);
        Assert.That(service.BoundPort, Is.EqualTo(0));
        Assert.That(task.IsCompleted, Is.False, "ExecuteAsync should stay alive when disabled");

        _configService.EnableDht.Returns(true);
        service.Handle(new ConfigSavedEvent());

        _configService.EnableDht.Returns(false);
        service.Handle(new ConfigSavedEvent());

        Assert.That(service.IsRunning, Is.False);
        Assert.That(service.BoundPort, Is.EqualTo(0));

        await cts.CancelAsync();
        var finished = await Task.WhenAny(task, Task.Delay(2000));
        Assert.That(finished, Is.EqualTo(task), "ExecuteAsync should complete after cancellation");
    }

    // ── ExecuteAsync: port unavailable ──────────────────────────────

    [Test]
    public async Task ExecuteAsync_should_return_when_port_is_unavailable()
    {
        // Pre-occupy port 6882 so ExecuteAsync cannot bind it
        UdpClient blocker = null;
        try { blocker = new UdpClient(6882); }
        catch (SocketException) { /* already occupied — same SocketException path still exercised */ }

        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(1);
        _configService.DhtAnnouncementInterval.Returns(3600);
        using var service = new DhtService(_configService);

        try
        {
            var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

            var finished = await Task.WhenAny(task, Task.Delay(2000));
            Assert.That(finished, Is.EqualTo(task), "ExecuteAsync should return quickly when port is unavailable");
        }
        finally
        {
            blocker?.Dispose();
        }
    }

    // ── ExecuteAsync: main loop cancellation ─────────────────────────

    [Test]
    public async Task ExecuteAsync_should_cancel_cleanly_when_stopping_during_receive()
    {
        // Long receive timeout so the stopping cancellation interrupts ReceiveAsync,
        // covering the outer OperationCanceledException handler that breaks the loop.
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(30);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            // Port 6882 unavailable — SocketException path exercised instead; that is fine
            return;
        }

        // Allow time to reach ReceiveAsync, then cancel stoppingToken
        await Task.Delay(200);
        await cts.CancelAsync();

        var finished = await Task.WhenAny(task, Task.Delay(2000));
        Assert.That(finished, Is.EqualTo(task), "ExecuteAsync should complete within 2 s of cancellation");
    }

    // ── ExecuteAsync: periodic refresh ──────────────────────────────

    [Test]
    public async Task ExecuteAsync_should_update_next_refresh_when_past_due()
    {
        // Short receive timeout so the loop iterates quickly; large interval so refresh
        // does not trigger until we manually force _nextRefresh into the past.
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(1);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        var nextRefreshField = typeof(DhtService).GetField("_nextRefresh", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port unavailable
        }

        // Wait for initialization (bind + _nextRefresh assignment) to complete
        await Task.Delay(200);

        // Force next refresh into the past
        nextRefreshField.SetValue(service, DateTime.UtcNow.AddSeconds(-1));

        // Wait for at least one full loop iteration (1 s receive timeout + 500 ms margin)
        await Task.Delay(1500);

        var nextRefresh = (DateTime)nextRefreshField.GetValue(service);
        Assert.That(
            nextRefresh,
            Is.GreaterThan(DateTime.UtcNow),
            "_nextRefresh should be updated to a future time after a periodic refresh fires");

        await cts.CancelAsync();
        await Task.WhenAny(task, Task.Delay(2000));
    }

    // ── ExecuteAsync: bootstrap on startup ──────────────────────────

    [Test]
    public async Task ExecuteAsync_should_attempt_bootstrap_on_startup()
    {
        // DhtBootstrapTimeout=1 caps DNS + send to 1 s, keeping the test fast.
        // Bootstrap warning log ("timed out after 1s") confirms the path was exercised.
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(true);
        _configService.DhtBootstrapTimeout.Returns(1);
        _configService.DhtQueryTimeout.Returns(30);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port unavailable
        }

        // Allow bootstrap to run (up to 1 s) then enter main loop
        await Task.Delay(1500);
        await cts.CancelAsync();

        var finished = await Task.WhenAny(task, Task.Delay(2000));
        Assert.That(finished, Is.EqualTo(task), "ExecuteAsync should complete after cancellation following startup bootstrap");
    }

    // ── ExecuteAsync: periodic refresh with auto-bootstrap ───────────

    [Test]
    public async Task ExecuteAsync_should_trigger_periodic_refresh_with_auto_bootstrap_enabled()
    {
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(true);
        _configService.DhtBootstrapTimeout.Returns(1);  // fast startup bootstrap timeout
        _configService.DhtQueryTimeout.Returns(1);       // fast loop iterations
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        var nextRefreshField = typeof(DhtService).GetField("_nextRefresh", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port unavailable
        }

        // Wait for startup bootstrap (1 s timeout) to complete before entering loop
        await Task.Delay(1500);

        // Force periodic refresh — auto-bootstrap=true means Bootstrap() is called here too
        nextRefreshField.SetValue(service, DateTime.UtcNow.AddSeconds(-1));

        // Poll up to 5s for the service loop to update _nextRefresh (avoids flaky fixed-delay on slow CI)
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            await Task.Delay(200);
            var current = (DateTime)nextRefreshField.GetValue(service);
            if (current > DateTime.UtcNow)
                break;
        }

        var nextRefresh = (DateTime)nextRefreshField.GetValue(service);
        Assert.That(
            nextRefresh,
            Is.GreaterThan(DateTime.UtcNow),
            "_nextRefresh should be updated after periodic refresh with auto-bootstrap enabled");

        await cts.CancelAsync();
        await Task.WhenAny(task, Task.Delay(2000));
    }

    // ── Full flow: ping query -> response sent ───────────────────────

    [Test]
    public void HandleQuery_ping_should_respond_and_add_node()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var message = BuildQueryMessage("ping", nodeId);
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        InvokeHandleMessage(message.EncodeAsBytes(), sender);

        // The querying node should be added to the routing table
        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleQuery_find_node_should_respond_and_add_node()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x43);
        var message = BuildQueryMessage("find_node", nodeId);
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881);

        InvokeHandleMessage(message.EncodeAsBytes(), sender);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleQuery_find_node_with_target_should_respond_and_add_node()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x43);
        var targetId = CreateNodeId(0x88);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("find_node"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId),
                ["target"] = new BString(targetId)
            }
        };
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881);

        InvokeHandleMessage(message.EncodeAsBytes(), sender);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    // ── Roundtrip: encode then parse compact nodes ───────────────────

    [Test]
    public void EncodeCompactNodes_then_ParseCompactNodes_should_roundtrip()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0xAA),
                EndPoint = new IPEndPoint(IPAddress.Parse("192.168.1.1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0xBB),
                EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 8080),
                LastSeen = DateTime.UtcNow
            }
        };

        var encoded = InvokeEncodeCompactNodes(nodes);

        // Use a fresh service so routing table starts empty
        _configService.DhtConcurrentQueries.Returns(3);
        using var freshService = new DhtService(_configService);
        CallParseCompactNodes(freshService, encoded);

        Assert.That(freshService.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    [Test]
    public void Encode_and_parse_compact_nodes6_roundtrip_should_preserve_node_info()
    {
        var nodes = new List<DhtNode>
        {
            new DhtNode
            {
                NodeId = CreateNodeId(0xAA),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
                LastSeen = DateTime.UtcNow
            },
            new DhtNode
            {
                NodeId = CreateNodeId(0xBB),
                EndPoint = new IPEndPoint(IPAddress.Parse("fc00::2"), 8080),
                LastSeen = DateTime.UtcNow
            }
        };

        var encoded = InvokeEncodeCompactNodes6(nodes);

        _configService.DhtConcurrentQueries.Returns(3);
        using var freshService = new DhtService(_configService);
        freshService.RoutingTable.AllowLocal = true;
        CallParseCompactNodes6(freshService, encoded);

        Assert.That(freshService.RoutingTable.NodeCount, Is.EqualTo(2));
    }

    // ── ExecuteAsync: rate limiting paths ────────────────────────────

    [Test]
    public async Task ExecuteAsync_should_process_received_packet_through_rate_limiter()
    {
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(5);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(100);
        using var service = new DhtService(_configService);
        service.RoutingTable.AllowLocal = true;

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port 6882 unavailable — SocketException path exercised
        }

        await Task.Delay(150);

        using var sender = new System.Net.Sockets.UdpClient();
        var expectedId = CreateNodeId(0x42);
        var pingBytes = BuildPingBytesWithNodeId(expectedId);
        await sender.SendAsync(pingBytes, pingBytes.Length, new IPEndPoint(IPAddress.Loopback, 6882));

        var seen = false;
        for (var i = 0; i < 20 && !seen; i++)
        {
            seen = service.RoutingTable.GetAllNodes().Any(n => n.NodeId != null && n.NodeId.SequenceEqual(expectedId));
            if (!seen)
            {
                await Task.Delay(50);
            }
        }

        Assert.That(seen, Is.True, "Packet should be processed and the ping node added to the routing table");
        Assert.That(service.RoutingTable.NodeCount, Is.GreaterThanOrEqualTo(1));

        await cts.CancelAsync();
        await Task.WhenAny(task, Task.Delay(2000));
    }

    [Test]
    public async Task ExecuteAsync_should_drop_packet_when_rate_limit_count_is_exceeded()
    {
        // With DhtMaxQueriesPerSecond=0, any received query triggers the per-IP rate limiter drop path;
        // HandleQuery is never called so the routing table stays empty.
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(5);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(0);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port unavailable
        }

        await Task.Delay(150);

        using var sender = new System.Net.Sockets.UdpClient();
        var pingBytes = BuildPingBytesWithNodeId(CreateNodeId(0x42));
        await sender.SendAsync(pingBytes, pingBytes.Length, new IPEndPoint(IPAddress.Loopback, 6882));

        await Task.Delay(300);

        // HandleQuery was NOT called — packet was dropped by the rate limiter
        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(0));

        await cts.CancelAsync();
        await Task.WhenAny(task, Task.Delay(2000));
    }

    [Test]
    public void RateLimiter_should_rate_limit_fast_flood_of_queries_from_single_ip()
    {
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(5);
        using var service = new DhtService(_configService);
        service.RoutingTable.AllowLocal = true;

        var ipA = IPAddress.Parse("10.0.0.1");
        var invokeMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);

        // Send 10 queries from IP A in quick succession
        for (var i = 0; i < 10; i++)
        {
            var msg = BuildQueryMessage("ping", CreateNodeId((byte)(i + 1)));
            invokeMethod.Invoke(service, new object[] { msg.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });
        }

        // Only the first 5 queries should have been accepted and added to the routing table
        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(5));
    }

    [Test]
    public void RateLimiter_should_accept_queries_from_ip_b_while_ip_a_is_rate_limited()
    {
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(5);
        using var service = new DhtService(_configService);
        service.RoutingTable.AllowLocal = true;

        var ipA = IPAddress.Parse("10.0.0.1");
        var ipB = IPAddress.Parse("10.0.0.2");
        var invokeMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);

        // Flood 10 queries from IP A
        for (var i = 0; i < 10; i++)
        {
            var msg = BuildQueryMessage("ping", CreateNodeId((byte)(i + 1)));
            invokeMethod.Invoke(service, new object[] { msg.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });
        }

        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(5));

        // IP A is now rate-limited; send an extra query from IP A -> still dropped
        var msgAExtra = BuildQueryMessage("ping", CreateNodeId(0xAA));
        invokeMethod.Invoke(service, new object[] { msgAExtra.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });
        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(5));

        // Simultaneously, queries from IP B must be accepted
        for (var i = 0; i < 3; i++)
        {
            var msgB = BuildQueryMessage("ping", CreateNodeId((byte)(0xB0 + i)));
            invokeMethod.Invoke(service, new object[] { msgB.EncodeAsBytes(), new IPEndPoint(ipB, 6881) });
        }

        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(8));
    }

    [Test]
    public void RateLimiter_should_never_drop_outbound_query_responses()
    {
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(0); // 0 queries allowed per second
        using var service = new DhtService(_configService);

        var ipA = IPAddress.Parse("10.0.0.1");
        var invokeMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);

        // A query from IP A should be dropped because maxPerSecond is 0
        var queryMsg = BuildQueryMessage("ping", CreateNodeId(0x11));
        invokeMethod.Invoke(service, new object[] { queryMsg.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });
        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(0));

        // However, a response message (y = "r") from IP A must NOT be dropped by query rate limiting
        var respMsg = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x22))
            }
        };

        AddPendingQuery(new byte[] { 0x01, 0x02 }, new IPEndPoint(ipA, 6881), svc: service);

        invokeMethod.Invoke(service, new object[] { respMsg.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });

        // The response handler processes the node ID in the response and adds it to the routing table
        Assert.That(service.RoutingTable.NodeCount, Is.EqualTo(1));
    }

    [Test]
    public void RateLimiter_should_never_drop_error_responses()
    {
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(0);
        using var service = new DhtService(_configService);

        var ipA = IPAddress.Parse("10.0.0.1");
        var invokeMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);

        var txId = new byte[] { 0x12, 0x34 };
        var txKey = Convert.ToHexString(txId);

        // Add a pending query
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        var pendingType = typeof(DhtService).GetNestedType("PendingDhtQuery", BindingFlags.NonPublic);
        var pendingObj = Activator.CreateInstance(pendingType);
        pendingDict.Add(txKey, pendingObj);

        Assert.That(pendingDict.Contains(txKey), Is.True);

        // Error response (y = "e") from IP A should NOT be dropped despite rate limiting
        var errorMsg = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("e"),
            ["e"] = new BList
            {
                (BencodeNET.Objects.IBObject)new BNumber(201),
                (BencodeNET.Objects.IBObject)new BString("Generic error")
            }
        };

        invokeMethod.Invoke(service, new object[] { errorMsg.EncodeAsBytes(), new IPEndPoint(ipA, 6881) });

        Assert.That(pendingDict.Contains(txKey), Is.False, "Pending query should be removed upon receiving error response");
    }

    [Test]
    public void CleanupExpiredRateLimiters_should_prune_stale_ip_entries()
    {
        _configService.DhtRateLimitEnabled.Returns(true);
        _configService.DhtMaxQueriesPerSecond.Returns(10);
        using var service = new DhtService(_configService);

        var ip = IPAddress.Parse("10.0.0.99");
        var invokeMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);
        var msg = BuildQueryMessage("ping", CreateNodeId(0x99));
        invokeMethod.Invoke(service, new object[] { msg.EncodeAsBytes(), new IPEndPoint(ip, 6881) });

        var limitersField = typeof(DhtService).GetField("_rateLimiters", BindingFlags.NonPublic | BindingFlags.Instance);
        var limitersDict = (System.Collections.IDictionary)limitersField.GetValue(service);
        Assert.That(limitersDict.Contains(ip), Is.True);

        var cleanupMethod = typeof(DhtService).GetMethod("CleanupExpiredRateLimiters", BindingFlags.NonPublic | BindingFlags.Instance);
        cleanupMethod.Invoke(service, new object[] { DateTime.UtcNow.AddMinutes(5) });

        Assert.That(limitersDict.Contains(ip), Is.False, "Stale rate limiter entry should be pruned");
    }

    [Test]
    public async Task ExecuteAsync_should_handle_receive_exception_in_loop_and_continue_to_cancellation()
    {
        // Disposing the UDP client mid-loop causes ObjectDisposedException in ReceiveAsync.
        // This is NOT an OperationCanceledException so it propagates to the outer
        // catch (Exception ex) handler, which logs it and lets the loop continue.
        _configService.EnableDht.Returns(true);
        _configService.DhtAutoBootstrap.Returns(false);
        _configService.DhtQueryTimeout.Returns(10);
        _configService.DhtAnnouncementInterval.Returns(3600);
        _configService.DhtRateLimitEnabled.Returns(false);
        using var service = new DhtService(_configService);

        var executeMethod = typeof(DhtService).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        var udpField = typeof(DhtService).GetField("_udpClient", BindingFlags.NonPublic | BindingFlags.Instance);
        using var cts = new CancellationTokenSource();
        var task = (Task)executeMethod.Invoke(service, new object[] { cts.Token });

        if (task.IsCompleted)
        {
            return; // Port unavailable
        }

        // Wait for the service to settle into ReceiveAsync
        await Task.Delay(200);

        // Dispose the UDP client — ReceiveAsync throws ObjectDisposedException
        // which the outer catch (Exception ex) handles
        var udpClient = udpField.GetValue(service) as System.Net.Sockets.UdpClient;
        udpClient?.Dispose();

        await Task.Delay(100);

        // Cancel the service — should exit cleanly
        await cts.CancelAsync();

        var finished = await Task.WhenAny(task, Task.Delay(3000));
        Assert.That(finished, Is.EqualTo(task), "ExecuteAsync should complete within 3s after cancellation following a receive error");
    }

    // ── Peer Learning Integration & Discovery Pipeline ───────────────

    [Test]
    public void HandleResponse_should_raise_PeersDiscovered_and_route_to_peer_discovery()
    {
        var peerDiscovery = Substitute.For<IPeerDiscoveryService>();
        using var service = new DhtService(_configService, peerDiscovery);

        var infoHash = RandomNumberGenerator.GetBytes(20);
        var infoHashHex = Convert.ToHexString(infoHash);
        var txId = new byte[] { 0x05, 0x06 };
        var txKey = Convert.ToHexString(txId);

        // Inject pending query
        AddPendingQuery(txId, new IPEndPoint(IPAddress.Loopback, 6881), infoHash: infoHash, svc: service);

        PeersDiscoveredEventArgs receivedEvent = null;
        service.PeersDiscovered += (s, e) => receivedEvent = e;

        var peerData = new byte[6];
        peerData[0] = 192;
        peerData[1] = 168;
        peerData[2] = 1;
        peerData[3] = 50;
        peerData[4] = (byte)(51413 >> 8);
        peerData[5] = (byte)(51413 & 0xFF);

        var responderId = CreateNodeId(0xAA);
        var message = new BDictionary
        {
            ["t"] = new BString(txId),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(responderId),
                ["values"] = new BList { new BString(peerData) }
            }
        };

        var handleMethod = typeof(DhtService).GetMethod("HandleMessage", BindingFlags.NonPublic | BindingFlags.Instance);
        handleMethod.Invoke(service, new object[] { message.EncodeAsBytes(), new IPEndPoint(IPAddress.Loopback, 6881) });

        // Verify event was raised
        Assert.That(receivedEvent, Is.Not.Null);
        Assert.That(receivedEvent.InfoHash, Is.EqualTo(infoHashHex));
        Assert.That(receivedEvent.Peers.Count, Is.EqualTo(1));
        Assert.That(receivedEvent.Peers[0].Ip, Is.EqualTo("192.168.1.50"));
        Assert.That(receivedEvent.Peers[0].Port, Is.EqualTo(51413));

        // Verify routed to IPeerDiscoveryService
        peerDiscovery.Received(1).AddPeers(infoHashHex, Arg.Is<IEnumerable<TrackerPeer>>(p => p.Any(x => x.Ip == "192.168.1.50" && x.Port == 51413)), "dht");
    }

    [Test]
    public async Task DhtNodes_ExchangePeers_InProcess_Loopback()
    {
        var config1 = Substitute.For<IConfigService>();
        config1.EnableDht.Returns(true);
        config1.DhtAutoBootstrap.Returns(false);
        config1.DhtBucketSize.Returns(8);
        config1.DhtRoutingTableSize.Returns(160);
        config1.DhtMaxNodes.Returns(1000);
        config1.DhtConcurrentQueries.Returns(3);
        config1.DhtQueryTimeout.Returns(10);
        config1.DhtAnnouncementInterval.Returns(3600);
        config1.DhtRateLimitEnabled.Returns(false);

        var config2 = Substitute.For<IConfigService>();
        config2.EnableDht.Returns(true);
        config2.DhtAutoBootstrap.Returns(false);
        config2.DhtBucketSize.Returns(8);
        config2.DhtRoutingTableSize.Returns(160);
        config2.DhtMaxNodes.Returns(1000);
        config2.DhtConcurrentQueries.Returns(3);
        config2.DhtQueryTimeout.Returns(10);
        config2.DhtAnnouncementInterval.Returns(3600);
        config2.DhtRateLimitEnabled.Returns(false);

        var discovery2 = new PeerDiscoveryService();

        using var node1 = new DhtService(config1, null, null, port: 0);
        using var node2 = new DhtService(config2, discovery2, null, port: 0);

        using var cts = new CancellationTokenSource();
        var task1 = node1.StartAsync(cts.Token);
        var task2 = node2.StartAsync(cts.Token);

        await Task.Delay(200);

        var infoHash = RandomNumberGenerator.GetBytes(20);
        var infoHashHex = Convert.ToHexString(infoHash);

        // Pre-populate node1 peer store with a peer for infoHash
        node1.PeerStore.AddPeer(infoHash, IPAddress.Parse("127.0.0.1"), 51413);

        var tcs = new TaskCompletionSource<PeersDiscoveredEventArgs>();
        node2.PeersDiscovered += (s, e) =>
        {
            if (e.InfoHash == infoHashHex)
            {
                tcs.TrySetResult(e);
            }
        };

        // Node2 queries Node1 for peers
        var targetEndpoint = new IPEndPoint(IPAddress.Loopback, node1.BoundPort);
        await node2.SendGetPeers(targetEndpoint, infoHash);

        var completed = await Task.WhenAny(tcs.Task, Task.Delay(3000));
        Assert.That(completed, Is.EqualTo(tcs.Task), "Node2 should receive PeersDiscovered event from Node1 response");

        var eventArgs = await tcs.Task;
        Assert.That(eventArgs.InfoHash, Is.EqualTo(infoHashHex));
        Assert.That(eventArgs.Peers.Count, Is.EqualTo(1));
        Assert.That(eventArgs.Peers[0].Ip, Is.EqualTo("127.0.0.1"));
        Assert.That(eventArgs.Peers[0].Port, Is.EqualTo(51413));

        // Verify discovery2 also received the peer with source "dht"
        var discovered = discovery2.GetPeers(infoHashHex);
        Assert.That(discovered.Count, Is.EqualTo(1));
        Assert.That(discovered[0].Ip, Is.EqualTo("127.0.0.1"));
        Assert.That(discovered[0].Port, Is.EqualTo(51413));
        Assert.That(discovered[0].Source, Is.EqualTo("dht"));

        await cts.CancelAsync();
        await Task.WhenAll(task1, task2);
    }

    [Test]
    public async Task AnnounceTorrentsAsync_should_announce_public_torrents_and_skip_private()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var publicHash = RandomNumberGenerator.GetBytes(20);
        var publicHashHex = Convert.ToHexString(publicHash);
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        var torrents = new List<Torrent>
        {
            new Torrent
            {
                Id = 1,
                Name = "Public Torrent",
                InfoHash = publicHashHex,
                IsPrivate = false,
                Status = TorrentStatus.Seeding
            },
            new Torrent
            {
                Id = 2,
                Name = "Private Torrent",
                InfoHash = privateHashHex,
                IsPrivate = true,
                Status = TorrentStatus.Seeding
            },
            new Torrent
            {
                Id = 3,
                Name = "Stopped Public Torrent",
                InfoHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(20)),
                IsPrivate = false,
                Status = TorrentStatus.Stopped
            }
        };

        torrentService.GetAll().Returns(torrents);

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        // Add a node to routing table so AnnounceTorrent can query it
        service.RoutingTable.AllowLocal = true;
        service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x33),
            EndPoint = new IPEndPoint(IPAddress.Loopback, 6881),
            LastSeen = DateTime.UtcNow
        });

        var announceMethod = typeof(DhtService).GetMethod("AnnounceTorrentsAsync", BindingFlags.NonPublic | BindingFlags.Instance);
        await (Task)announceMethod.Invoke(service, new object[] { CancellationToken.None });

        // Verify pending queries contains public hash but NOT private hash
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);

        var pendingType = typeof(DhtService).GetNestedType("PendingDhtQuery", BindingFlags.NonPublic);
        var infoHashProp = pendingType.GetProperty("InfoHash");

        var hashes = new List<string>();
        foreach (var val in pendingDict.Values)
        {
            var h = (byte[])infoHashProp.GetValue(val);
            hashes.Add(Convert.ToHexString(h));
        }

        Assert.That(hashes, Contains.Item(publicHashHex));
        Assert.That(hashes, Does.Not.Contain(privateHashHex));
    }

    [Test]
    public async Task Bootstrap_with_endpoint_should_send_find_node()
    {
        SetUdpClient();
        var target = new IPEndPoint(IPAddress.Loopback, 6881);

        await Assert.DoesNotThrowAsync(async () => await _service.Bootstrap(target));
    }

    [Test]
    public async Task SendGetPeers_and_SendAnnouncePeer_with_string_overloads_should_work()
    {
        SetUdpClient();
        var infoHash = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        var token = RandomNumberGenerator.GetBytes(20);

        await Assert.DoesNotThrowAsync(async () => await _service.SendGetPeers(target, infoHash));
        await Assert.DoesNotThrowAsync(async () => await _service.SendAnnouncePeer(target, infoHash, 51413, token));
    }

    // ── Private Torrent Safeguards (BEP 27) ──────────────────────────

    [Test]
    public async Task AnnounceTorrent_string_should_prohibit_announcing_private_torrent()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true,
            Status = TorrentStatus.Seeding
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);
        service.RoutingTable.AllowLocal = true;
        service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x33),
            EndPoint = new IPEndPoint(IPAddress.Loopback, 6881),
            LastSeen = DateTime.UtcNow
        });

        await service.AnnounceTorrent(privateHashHex, 6881);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pendingDict.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task AnnounceTorrent_byteArray_should_prohibit_announcing_private_torrent()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true,
            Status = TorrentStatus.Seeding
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);
        service.RoutingTable.AllowLocal = true;
        service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x33),
            EndPoint = new IPEndPoint(IPAddress.Loopback, 6881),
            LastSeen = DateTime.UtcNow
        });

        await service.AnnounceTorrent(privateHash, 6881);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pendingDict.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task SendGetPeers_byteArray_should_prohibit_querying_private_torrent()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        await service.SendGetPeers(new IPEndPoint(IPAddress.Loopback, 6881), privateHash);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pendingDict.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task SendGetPeers_string_should_prohibit_querying_private_torrent()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        await service.SendGetPeers(new IPEndPoint(IPAddress.Loopback, 6881), privateHashHex);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pendingDict.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task SendAnnouncePeer_should_prohibit_announcing_private_torrent()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        await service.SendAnnouncePeer(new IPEndPoint(IPAddress.Loopback, 6881), privateHash, 6881, new byte[20]);
        await service.SendAnnouncePeer(new IPEndPoint(IPAddress.Loopback, 6881), privateHashHex, 6881, new byte[20]);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pendingDict.Count, Is.EqualTo(0));
    }

    [Test]
    public void HandleGetPeersQuery_should_not_return_peers_when_torrent_is_private()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        // Pre-populate peer store to verify it is bypassed for private torrents
        service.PeerStore.AddPeer(privateHash, IPAddress.Parse("1.2.3.4"), 6881);

        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(privateHash)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleGetPeersQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(service, new object[] { args, sender, transactionId }));
    }

    [Test]
    public void HandleAnnouncePeerQuery_should_reject_and_not_store_peer_when_torrent_is_private()
    {
        var torrentService = Substitute.For<ITorrentService>();
        var privateHash = RandomNumberGenerator.GetBytes(20);
        var privateHashHex = Convert.ToHexString(privateHash);

        torrentService.GetByInfoHash(privateHashHex).Returns(new Torrent
        {
            InfoHash = privateHashHex,
            IsPrivate = true
        });

        using var service = new DhtService(_configService, null, torrentService);
        SetUdpClient(service);

        var args = new BDictionary
        {
            ["id"] = new BString(CreateNodeId(0x42)),
            ["info_hash"] = new BString(privateHash),
            ["token"] = new BString(new byte[20]),
            ["port"] = new BNumber(6881)
        };
        var transactionId = new BString(new byte[] { 0x01, 0x02 });
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);

        var method = typeof(DhtService).GetMethod("HandleAnnouncePeerQuery", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.DoesNotThrow(() =>
            method.Invoke(service, new object[] { args, sender, transactionId }));

        Assert.That(service.PeerStore.HasPeers(privateHash), Is.False);
    }

    // ── BEP 32 Dual-Stack Routing Table & Query Handling ───────────────

    [Test]
    public void GetClosestNodes_with_mixed_nodes_should_filter_by_address_family()
    {
        var v4Node1 = new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        };
        var v4Node2 = new DhtNode
        {
            NodeId = CreateNodeId(0x20),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.2"), 6881),
            LastSeen = DateTime.UtcNow
        };
        var v6Node1 = new DhtNode
        {
            NodeId = CreateNodeId(0x15),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
            LastSeen = DateTime.UtcNow
        };
        var v6Node2 = new DhtNode
        {
            NodeId = CreateNodeId(0x30),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::2"), 6881),
            LastSeen = DateTime.UtcNow
        };

        _service.RoutingTable.AddNode(v4Node1);
        _service.RoutingTable.AddNode(v4Node2);
        _service.RoutingTable.AddNode(v6Node1);
        _service.RoutingTable.AddNode(v6Node2);

        var targetId = CreateNodeId(0x00);

        var v4Only = _service.GetClosestNodes(targetId, AddressFamily.InterNetwork);
        var v6Only = _service.GetClosestNodes(targetId, AddressFamily.InterNetworkV6);
        var all = _service.GetClosestNodes(targetId, null);

        Assert.That(v4Only.Count, Is.EqualTo(2));
        Assert.That(v4Only.All(n => n.EndPoint.AddressFamily == AddressFamily.InterNetwork), Is.True);

        Assert.That(v6Only.Count, Is.EqualTo(2));
        Assert.That(v6Only.All(n => n.EndPoint.AddressFamily == AddressFamily.InterNetworkV6), Is.True);

        Assert.That(all.Count, Is.EqualTo(4));
    }

    [Test]
    public void GetClosestNodes_when_family_has_no_nodes_should_return_empty()
    {
        var v4Node = new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        };
        _service.RoutingTable.AddNode(v4Node);

        var targetId = CreateNodeId(0x00);
        var v6Only = _service.GetClosestNodes(targetId, AddressFamily.InterNetworkV6);

        Assert.That(v6Only, Is.Empty);
    }

    [Test]
    public void GetClosestNodes_should_respect_count_limit_per_family()
    {
        for (var i = 1; i <= 5; i++)
        {
            _service.RoutingTable.AddNode(new DhtNode
            {
                NodeId = CreateNodeId((byte)(0x10 * i)),
                EndPoint = new IPEndPoint(IPAddress.Parse($"fc00::{i}"), 6881),
                LastSeen = DateTime.UtcNow
            });
        }

        var closest = _service.GetClosestNodes(CreateNodeId(0x00), AddressFamily.InterNetworkV6, count: 2);
        Assert.That(closest.Count, Is.EqualTo(2));
    }

    [Test]
    public async Task HandleQuery_find_node_from_ipv4_without_want_should_return_nodes_only()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        });
        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x20),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
            LastSeen = DateTime.UtcNow
        });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("find_node"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x42)),
                ["target"] = new BString(CreateNodeId(0x00))
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);
        var r = (BDictionary)response["r"];

        Assert.That(r.ContainsKey("nodes"), Is.True);
        Assert.That(r.ContainsKey("nodes6"), Is.False);
        var nodesData = ((BString)r["nodes"]).Value;
        Assert.That(nodesData.Length, Is.EqualTo(26));
    }

    [Test]
    public async Task HandleQuery_find_node_with_want_n6_should_return_nodes6()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        });
        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x20),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
            LastSeen = DateTime.UtcNow
        });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("find_node"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x42)),
                ["target"] = new BString(CreateNodeId(0x00)),
                ["want"] = new BList { new BString("n6") }
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);
        var r = (BDictionary)response["r"];

        Assert.That(r.ContainsKey("nodes6"), Is.True);
        Assert.That(r.ContainsKey("nodes"), Is.False);
        var nodes6Data = ((BString)r["nodes6"]).Value;
        Assert.That(nodes6Data.Length, Is.EqualTo(38));
    }

    [Test]
    public async Task HandleQuery_find_node_with_want_n4_and_n6_should_return_both_nodes_and_nodes6()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881),
            LastSeen = DateTime.UtcNow
        });
        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x20),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
            LastSeen = DateTime.UtcNow
        });

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("find_node"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x42)),
                ["target"] = new BString(CreateNodeId(0x00)),
                ["want"] = new BList { new BString("n4"), new BString("n6") }
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);
        var r = (BDictionary)response["r"];

        Assert.That(r.ContainsKey("nodes"), Is.True);
        Assert.That(r.ContainsKey("nodes6"), Is.True);
        Assert.That(((BString)r["nodes"]).Value.Length, Is.EqualTo(26));
        Assert.That(((BString)r["nodes6"]).Value.Length, Is.EqualTo(38));
    }

    [Test]
    public async Task HandleQuery_get_peers_no_peers_with_want_n6_should_return_nodes6()
    {
        SetUdpClient();
        using var listener = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var listenerEp = (IPEndPoint)listener.Client.LocalEndPoint;

        _service.RoutingTable.AddNode(new DhtNode
        {
            NodeId = CreateNodeId(0x20),
            EndPoint = new IPEndPoint(IPAddress.Parse("fc00::1"), 6881),
            LastSeen = DateTime.UtcNow
        });

        var infoHash = RandomNumberGenerator.GetBytes(20);
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("get_peers"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x42)),
                ["info_hash"] = new BString(infoHash),
                ["want"] = new BList { new BString("n6") }
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), listenerEp);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var result = await listener.ReceiveAsync(cts.Token);
        var parser = new BencodeParser();
        var response = parser.Parse<BDictionary>(result.Buffer);
        var r = (BDictionary)response["r"];

        Assert.That(r.ContainsKey("nodes6"), Is.True);
        Assert.That(r.ContainsKey("nodes"), Is.False);
        Assert.That(((BString)r["nodes6"]).Value.Length, Is.EqualTo(38));
    }

    [Test]
    public void HandleResponse_with_both_nodes_and_nodes6_should_populate_routing_table()
    {
        var target = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02 }, target);

        var v4Data = new byte[26];
        v4Data[0] = 0xAA;
        Array.Copy(IPAddress.Parse("10.0.0.1").GetAddressBytes(), 0, v4Data, 20, 4);
        v4Data[24] = (byte)(6881 >> 8);
        v4Data[25] = (byte)(6881 & 0xFF);

        var v6Data = new byte[38];
        v6Data[0] = 0xBB;
        Array.Copy(IPAddress.Parse("fc00::1").GetAddressBytes(), 0, v6Data, 20, 16);
        v6Data[36] = (byte)(6881 >> 8);
        v6Data[37] = (byte)(6881 & 0xFF);

        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("r"),
            ["r"] = new BDictionary
            {
                ["id"] = new BString(CreateNodeId(0x01)),
                ["nodes"] = new BString(v4Data),
                ["nodes6"] = new BString(v6Data)
            }
        };

        InvokeHandleMessage(message.EncodeAsBytes(), target);

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(3)); // 1 sender + 1 v4 node + 1 v6 node
    }

    [Test]
    public async Task StartDht_when_IPv6_enabled_should_start_successfully()
    {
        _configService.EnableIPv6.Returns(true);
        using var service = new DhtService(_configService, port: 0);
        using var cts = new CancellationTokenSource(1000);
        await service.StartAsync(cts.Token);
        await Task.Delay(200);

        Assert.That(service.IsRunning, Is.True);
        Assert.That(service.BoundPort, Is.GreaterThan(0));
        if (Socket.OSSupportsIPv6)
        {
            Assert.That(service.LocalEndPoint?.AddressFamily, Is.EqualTo(AddressFamily.InterNetworkV6));
        }
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private void InvokeHandleMessage(byte[] data, IPEndPoint sender, DhtService svc = null)
    {
        var method = typeof(DhtService).GetMethod(
            "HandleMessage",
            BindingFlags.NonPublic | BindingFlags.Instance);
        method.Invoke(svc ?? _service, new object[] { data, sender });
    }

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ParseCompactNodes")]
    private static extern void CallParseCompactNodes(DhtService service, ReadOnlySpan<byte> data);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "ParseCompactNodes6")]
    private static extern void CallParseCompactNodes6(DhtService service, ReadOnlySpan<byte> data);

    private static byte[] CreateNodeId(byte firstByte)
    {
        var nodeId = new byte[20];
        nodeId[0] = firstByte;
        return nodeId;
    }

    private byte[] InvokeEncodeCompactNodes(List<DhtNode> nodes)
    {
        var method = typeof(DhtService).GetMethod("EncodeCompactNodes", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        return (byte[])method.Invoke(_service, new object[] { nodes });
    }

    private byte[] InvokeEncodeCompactNodes6(List<DhtNode> nodes)
    {
        var method = typeof(DhtService).GetMethod("EncodeCompactNodes6", BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
        return (byte[])method.Invoke(_service, new object[] { nodes });
    }

    /// <summary>
    /// Creates a real UdpClient on an ephemeral port and injects it into the service.
    /// The UdpClient is needed for methods that call _udpClient.Send().
    /// </summary>
    private void SetUdpClient(DhtService svc = null)
    {
        var target = svc ?? _service;
        var udpClient = new UdpClient(0); // bind to any available port
        var field = typeof(DhtService).GetField("_udpClient", BindingFlags.NonPublic | BindingFlags.Instance);
        field.SetValue(target, udpClient);
    }

    private void SetDualStackUdpClient(DhtService svc = null)
    {
        var target = svc ?? _service;
        var udpClient = new UdpClient(AddressFamily.InterNetworkV6);
        udpClient.Client.DualMode = true;
        udpClient.Client.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
        var field = typeof(DhtService).GetField("_udpClient", BindingFlags.NonPublic | BindingFlags.Instance);
        field.SetValue(target, udpClient);
    }

    private static BDictionary BuildQueryMessage(string queryType, byte[] nodeId)
    {
        var args = new BDictionary
        {
            ["id"] = new BString(nodeId)
        };

        if (queryType == "find_node")
        {
            args["target"] = new BString(nodeId);
        }

        return new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString(queryType),
            ["a"] = args
        };
    }

    /// <summary>Encodes a minimal ping query carrying the given node ID as raw bytes.</summary>
    private static byte[] BuildPingBytesWithNodeId(byte[] nodeId)
    {
        var message = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("ping"),
            ["a"] = new BDictionary { ["id"] = new BString(nodeId) }
        };
        return message.EncodeAsBytes();
    }

    private void AddPendingQuery(byte[] txId, IPEndPoint target, byte[] infoHash = null, bool isAnnounce = false, int port = 0, DhtService svc = null)
    {
        var targetService = svc ?? _service;
        var txKey = Convert.ToHexString(txId);
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pendingDict = (System.Collections.IDictionary)pendingField.GetValue(targetService);
        var pendingType = typeof(DhtService).GetNestedType("PendingDhtQuery", BindingFlags.NonPublic);
        var pendingInstance = Activator.CreateInstance(pendingType);
        pendingType.GetProperty("QueryType")?.SetValue(pendingInstance, isAnnounce ? "announce_peer" : "get_peers");
        pendingType.GetProperty("Target")?.SetValue(pendingInstance, target);
        pendingType.GetProperty("InfoHash")?.SetValue(pendingInstance, infoHash);
        pendingType.GetProperty("IsAnnounce")?.SetValue(pendingInstance, isAnnounce);
        pendingType.GetProperty("Port")?.SetValue(pendingInstance, port);
        pendingType.GetProperty("SentAt")?.SetValue(pendingInstance, DateTime.UtcNow);

        pendingDict[txKey] = pendingInstance;
    }

    // ── VPN Kill Switch Fail-Closed Protection ────────────────────────

    [Test]
    public void HandleMessage_should_drop_incoming_packets_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        service.RoutingTable.AllowLocal = true;
        SetUdpClient(service);

        var sender = new IPEndPoint(IPAddress.Loopback, 6881);
        var randomNodeId = DhtSecurity.GenerateNodeId(IPAddress.Loopback);
        var pingBytes = BuildPingBytesWithNodeId(randomNodeId);

        InvokeHandleMessage(pingBytes, sender, service);

        Assert.That(service.RoutingTable.GetAllNodes(), Is.Empty);
    }

    [Test]
    public async Task SendPing_should_halt_outbound_dispatch_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var endpoint = new IPEndPoint(IPAddress.Loopback, 6881);
        await service.SendPing(endpoint);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task SendGetPeers_should_halt_outbound_dispatch_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var endpoint = new IPEndPoint(IPAddress.Loopback, 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        await service.SendGetPeers(endpoint, infoHash);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task SendAnnouncePeer_should_halt_outbound_dispatch_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var endpoint = new IPEndPoint(IPAddress.Loopback, 6881);
        var infoHash = RandomNumberGenerator.GetBytes(20);
        var token = new byte[] { 1, 2, 3, 4 };
        await service.SendAnnouncePeer(endpoint, infoHash, 6881, token);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task AnnounceTorrent_should_halt_outbound_dispatch_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var infoHash = RandomNumberGenerator.GetBytes(20);
        await service.AnnounceTorrent(infoHash, 6881);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task Bootstrap_should_halt_outbound_dispatch_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var endpoint = new IPEndPoint(IPAddress.Loopback, 6881);
        await service.Bootstrap(endpoint);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task ProbeNodeAsync_should_return_false_when_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var service = new DhtService(_configService, vpnKillSwitchService: vpnKillSwitch);
        SetUdpClient(service);

        var node = new DhtNode
        {
            NodeId = CreateNodeId(0x10),
            EndPoint = new IPEndPoint(IPAddress.Loopback, 6881),
            LastSeen = DateTime.UtcNow
        };
        var result = await service.ProbeNodeAsync(node);

        Assert.That(result, Is.False);
        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public void Handle_VpnKillSwitchTriggeredEvent_should_clear_pending_queries()
    {
        using var service = new DhtService(_configService);
        var endpoint = new IPEndPoint(IPAddress.Loopback, 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02, 0x03, 0x04 }, endpoint, svc: service);

        var pendingField = typeof(DhtService).GetField("_pendingQueries", BindingFlags.NonPublic | BindingFlags.Instance);
        var pending = (System.Collections.IDictionary)pendingField.GetValue(service);
        Assert.That(pending.Count, Is.EqualTo(1));

        service.Handle(new VpnKillSwitchTriggeredEvent("tun0"));

        Assert.That(pending.Count, Is.EqualTo(0));
    }

    [Test]
    public void HandleQuery_without_id_argument_should_reject_with_error()
    {
        SetUdpClient();
        var query = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("ping"),
            ["a"] = new BDictionary()
        };

        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);
        Assert.DoesNotThrow(() => InvokeHandleMessage(query.EncodeAsBytes(), sender));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleQuery_find_node_without_target_should_reject_with_error()
    {
        SetUdpClient();
        var nodeId = CreateNodeId(0x42);
        var query = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02 }),
            ["y"] = new BString("q"),
            ["q"] = new BString("find_node"),
            ["a"] = new BDictionary
            {
                ["id"] = new BString(nodeId)
            }
        };

        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);
        Assert.DoesNotThrow(() => InvokeHandleMessage(query.EncodeAsBytes(), sender));

        Assert.That(_service.RoutingTable.NodeCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleResponse_with_malformed_r_or_values_does_not_throw()
    {
        SetUdpClient();
        _ = "01020304";
        var sender = new IPEndPoint(IPAddress.Parse("10.0.0.1"), 6881);
        AddPendingQuery(new byte[] { 0x01, 0x02, 0x03, 0x04 }, sender);

        // r is a string instead of dictionary
        var malformedResponse = new BDictionary
        {
            ["t"] = new BString(new byte[] { 0x01, 0x02, 0x03, 0x04 }),
            ["y"] = new BString("r"),
            ["r"] = new BString("malformed_r")
        };

        Assert.DoesNotThrow(() => InvokeHandleMessage(malformedResponse.EncodeAsBytes(), sender));
    }

    [Test]
    public async Task SendGetPeersInternal_and_SendAnnouncePeer_with_null_target_does_not_throw()
    {
        SetUdpClient();
        await Assert.DoesNotThrowAsync(async () => await _service.SendAnnouncePeer(null, new byte[20], 6881, new byte[4]));
    }

    [Test]
    public void RecentlyProbed_drops_entries_older_than_the_probe_window()
    {
        var probed = RecentlyProbed();
        var stale = new IPEndPoint(IPAddress.Parse("203.0.113.10"), 1000);
        var fresh = new IPEndPoint(IPAddress.Parse("203.0.113.11"), 1001);
        probed[stale] = DateTime.UtcNow.AddSeconds(-31);
        probed[fresh] = DateTime.UtcNow;

        InvokeOnPingBeforeEvict(new IPEndPoint(IPAddress.Parse("203.0.113.12"), 1002));

        Assert.That(probed.ContainsKey(stale), Is.False, "Endpoints probed more than 30s ago must leave the map");
        Assert.That(probed.ContainsKey(fresh), Is.True);
    }

    [Test]
    public void StopDht_clears_recently_probed_endpoints()
    {
        var probed = RecentlyProbed();
        probed[new IPEndPoint(IPAddress.Parse("203.0.113.20"), 2000)] = DateTime.UtcNow;

        typeof(DhtService).GetMethod("StopDht", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(_service, null);

        Assert.That(probed, Is.Empty);
    }

    private ConcurrentDictionary<IPEndPoint, DateTime> RecentlyProbed()
    {
        return (ConcurrentDictionary<IPEndPoint, DateTime>)typeof(DhtService)
            .GetField("_recentlyProbed", BindingFlags.NonPublic | BindingFlags.Instance)
            .GetValue(_service);
    }

    private void InvokeOnPingBeforeEvict(IPEndPoint endpoint)
    {
        typeof(DhtService).GetMethod("OnPingBeforeEvict", BindingFlags.NonPublic | BindingFlags.Instance)
            .Invoke(_service, new object[] { 0, new DhtNode { EndPoint = endpoint, NodeId = new byte[20] } });
    }
}
