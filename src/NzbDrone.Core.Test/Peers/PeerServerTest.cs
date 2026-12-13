using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using BencodeNET.Objects;
using NSubstitute;
using NUnit.Framework;
using NzbDrone.Core.Blocklist;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.Network;
using NzbDrone.Core.Network.Vpn;
using NzbDrone.Core.Peers;
using NzbDrone.Core.Peers.Encryption;
using NzbDrone.Core.Peers.Extensions;
using NzbDrone.Core.Torrents;
using NzbDrone.Core.Trackers.MultiTracker;
using NzbDrone.Core.Transport;

namespace NzbDrone.Core.Test.Peers;

[TestFixture]
public class PeerServerTest
{
    private IConfigService _configService;
    private ITorrentService _torrentService;
    private IConnectionManager _connectionManager;
    private IPeerDiscoveryService _peerDiscovery;
    private IMultiTrackerManager _multiTracker;
    private IMseSkeyRegistry _mseSkeyRegistry;
    private PeerServer _server;
    private List<PeerConnection> _connections;
    private List<TcpListener> _listeners;
    private List<TcpClient> _clients;

    [SetUp]
    public void Setup()
    {
        _configService = Substitute.For<IConfigService>();
        _torrentService = Substitute.For<ITorrentService>();
        _connectionManager = Substitute.For<IConnectionManager>();
        _peerDiscovery = Substitute.For<IPeerDiscoveryService>();
        _multiTracker = Substitute.For<IMultiTrackerManager>();
        _mseSkeyRegistry = Substitute.For<IMseSkeyRegistry>();

        _configService.MaxGlobalConnections.Returns(200);
        _configService.ListeningPort.Returns(0);
        _configService.EncryptionMode.Returns("enabled");
        _configService.HandshakeTimeoutSeconds.Returns(1);
        _configService.MessageReadTimeoutSeconds.Returns(60);
        _configService.KeepAliveIntervalSeconds.Returns(120);
        _configService.PeerRequestCount.Returns(200);
        _configService.PeerIdleChance.Returns(0.0);
        _configService.PeerContactIntervalSeconds.Returns(300);
        _configService.PexMaxPeersPerMessage.Returns(50);

        _server = new PeerServer(_configService, _torrentService, _connectionManager, _peerDiscovery, _multiTracker, mseSkeyRegistry: _mseSkeyRegistry);
        _connectionManager.TryReserveSlot(Arg.Any<string>(), Arg.Any<bool>(), out Arg.Any<IConnectionReservation>())
            .Returns(x =>
            {
                x[2] = Substitute.For<IConnectionReservation>();
                return true;
            });
        _connectionManager.TryAdd(Arg.Any<PeerConnection>(), Arg.Any<IConnectionReservation>())
            .Returns(true);
        _connections = new List<PeerConnection>();
        _listeners = new List<TcpListener>();
        _clients = new List<TcpClient>();
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var conn in _connections)
        {
            try
            {
                conn.Dispose();
            }
            catch
            {
                // Best-effort test cleanup
            }
        }

        foreach (var client in _clients)
        {
            try
            {
                client.Dispose();
            }
            catch
            {
                // Best-effort test cleanup
            }
        }

        foreach (var listener in _listeners)
        {
            try
            {
                listener.Stop();
            }
            catch
            {
                // Best-effort test cleanup
            }
        }

        _server?.Dispose();
    }

    [Test]
    public void ConfigSaved_resizes_live_connection_limits()
    {
        _configService.MaxGlobalConnections.Returns(2);
        _configService.MaximumHalfOpenConnections.Returns(3);
        var server = new PeerServer(_configService, _torrentService, _connectionManager, _peerDiscovery, _multiTracker, mseSkeyRegistry: _mseSkeyRegistry);

        Assert.That(GetConnectionSemaphore(server).CurrentCount, Is.EqualTo(2));
        Assert.That(GetHalfOpenSemaphore(server).CurrentCount, Is.EqualTo(3));

        _configService.MaxGlobalConnections.Returns(7);
        _configService.MaximumHalfOpenConnections.Returns(9);
        server.Handle(new ConfigSavedEvent());

        Assert.That(GetConnectionSemaphore(server).CurrentCount, Is.EqualTo(7));
        Assert.That(GetHalfOpenSemaphore(server).CurrentCount, Is.EqualTo(9));
        server.Dispose();
    }

    [Test]
    public void ConfigSaved_rebinding_when_listening_port_changes()
    {
        typeof(PeerServer).GetProperty(nameof(PeerServer.ListeningPort))!.SetValue(_server, 6881);
        _configService.ListeningPort.Returns(18981);

        _server.Handle(new ConfigSavedEvent());

        Assert.That(GetRebindSignal(_server).CurrentCount, Is.EqualTo(1));
    }

    [Test]
    public void ConfigSaved_does_not_rebind_when_listening_port_is_unchanged()
    {
        typeof(PeerServer).GetProperty(nameof(PeerServer.ListeningPort))!.SetValue(_server, 6881);
        _configService.ListeningPort.Returns(6881);

        _server.Handle(new ConfigSavedEvent());

        Assert.That(GetRebindSignal(_server).CurrentCount, Is.EqualTo(0));
    }

    [Test]
    public async Task Dispose_does_not_fault_a_handshake_that_still_releases_its_slot()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var halfOpen = GetHalfOpenSemaphore();
        var initial = halfOpen.CurrentCount;
        using var cts = new CancellationTokenSource();
        var task = InvokeProcessIncomingClientAsync(serverTcp, cts.Token);

        for (var i = 0; i < 50 && halfOpen.CurrentCount == initial; i++)
        {
            await Task.Delay(10);
        }

        Assert.That(halfOpen.CurrentCount, Is.LessThan(initial));

        _server.Dispose();
        clientTcp.Close();

        var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3)));
        Assert.That(completed, Is.SameAs(task), "handshake worker did not finish after dispose");
        Assert.That(task.IsFaulted, Is.False);
        if (task.IsFaulted)
        {
            Assert.Fail(task.Exception?.ToString());
        }
    }

    private PeerConnection CreateTestConnection()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var client = new TcpClient();
        client.Connect(IPAddress.Loopback, port);
        _clients.Add(client);
        var serverTcp = listener.AcceptTcpClient();
        listener.Stop();

        var conn = new PeerConnection(serverTcp);
        _connections.Add(conn);
        return conn;
    }

    private EncryptionMode InvokeGetEncryptionMode()
    {
        var method = typeof(PeerServer).GetMethod(
            "GetEncryptionMode",
            BindingFlags.NonPublic | BindingFlags.Instance);
        return (EncryptionMode)method.Invoke(_server, Array.Empty<object>());
    }

    private void InvokeHandleMessage(PeerConnection connection, PeerMessage message, Torrent torrent = null)
    {
        var method = typeof(PeerServer).GetMethod(
            "HandleMessage",
            BindingFlags.NonPublic | BindingFlags.Instance);
        method.Invoke(_server, new object[] { connection, message, torrent });
    }

    private static void InvokeHandlePieceRequest(PeerConnection connection, byte[] payload)
    {
        var method = typeof(PeerServer).GetMethod(
            "HandlePieceRequest",
            BindingFlags.NonPublic | BindingFlags.Static);
        method.Invoke(null, new object[] { connection, payload });
    }

    private bool InvokeValidateInfoHash(byte[] skeyHash, PeerConnection connection = null)
    {
        var method = typeof(PeerServer).GetMethod(
            "ValidateInfoHash",
            BindingFlags.NonPublic | BindingFlags.Instance,
            new[] { typeof(byte[]), typeof(PeerConnection) });

        if (method != null)
        {
            return (bool)method.Invoke(_server, new object[] { skeyHash, connection });
        }

        var singleParam = typeof(PeerServer).GetMethod(
            "ValidateInfoHash",
            BindingFlags.NonPublic | BindingFlags.Instance,
            new[] { typeof(byte[]) });
        return (bool)singleParam.Invoke(_server, new object[] { skeyHash });
    }

    private ConcurrentDictionary<string, int> GetConnectionsPerIp(PeerServer server = null)
    {
        var target = server ?? _server;
        var field = typeof(PeerServer).GetField(
            "_connectionsPerIp",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (ConcurrentDictionary<string, int>)field.GetValue(target)!;
    }

    private void InvokeDecrementConnectionCount(string clientIp, PeerServer server = null)
    {
        var target = server ?? _server;
        var method = typeof(PeerServer).GetMethod(
            "DecrementConnectionCount",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        method.Invoke(target, new object[] { clientIp });
    }

    private SemaphoreSlim GetHalfOpenSemaphore(PeerServer server = null)
    {
        var target = server ?? _server;
        var field = typeof(PeerServer).GetField(
            "_halfOpenSemaphore",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (SemaphoreSlim)field.GetValue(target)!;
    }

    private SemaphoreSlim GetConnectionSemaphore(PeerServer server = null)
    {
        var target = server ?? _server;
        var field = typeof(PeerServer).GetField(
            "_connectionSemaphore",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (SemaphoreSlim)field.GetValue(target)!;
    }

    private Task InvokeProcessIncomingClientAsync(TcpClient client, CancellationToken ct, PeerServer server = null)
    {
        var target = server ?? _server;
        var method = typeof(PeerServer).GetMethod(
            "ProcessIncomingClientAsync",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (Task)method.Invoke(target, new object[] { client, ct })!;
    }

    // Constructor tests

    [Test]
    public void Constructor_should_create_server_with_config_dependencies()
    {
        Assert.That(_server, Is.Not.Null);
    }

    [Test]
    public void Constructor_should_use_max_global_connections_for_semaphore()
    {
        _configService.MaxGlobalConnections.Returns(50);
        var server = new PeerServer(_configService, _torrentService, _connectionManager, _peerDiscovery, _multiTracker);

        Assert.That(server, Is.Not.Null);
        server.Dispose();
    }

    [Test]
    public void Dispose_should_not_throw()
    {
        Assert.DoesNotThrow(() => _server.Dispose());
    }

    [Test]
    public void Dispose_should_not_throw_when_called_twice()
    {
        _server.Dispose();

        Assert.DoesNotThrow(() => _server.Dispose());
    }

    [Test]
    public void Dispose_releases_listener_cancellation_source()
    {
        var flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var ctsField = typeof(PeerServer).GetField("_listenerCts", flags);
        var cts = new CancellationTokenSource();
        ctsField.SetValue(_server, cts);

        var disposeBool = typeof(PeerServer).GetMethod("Dispose", flags, null, new[] { typeof(bool) }, null);
        disposeBool.Invoke(_server, new object[] { false });
        Assert.That(ctsField.GetValue(_server), Is.SameAs(cts));

        _server.Dispose();
        Assert.That(ctsField.GetValue(_server), Is.Null);
    }

    // GetEncryptionMode tests

    [Test]
    public void GetEncryptionMode_should_return_require_encrypted_for_required()
    {
        _configService.EncryptionMode.Returns("required");

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.RequireEncrypted));
    }

    [Test]
    public void GetEncryptionMode_should_return_require_encrypted_for_forced()
    {
        _configService.EncryptionMode.Returns("forced");

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.RequireEncrypted));
    }

    [TestCase("FORCED")]
    [TestCase("Required")]
    [TestCase("REQUIRED")]
    public void GetEncryptionMode_should_be_case_insensitive_for_require_encrypted(string mode)
    {
        _configService.EncryptionMode.Returns(mode);

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.RequireEncrypted));
    }

    [TestCase("disabled")]
    [TestCase("plain")]
    [TestCase("none")]
    [TestCase("DISABLED")]
    public void GetEncryptionMode_should_return_prefer_plain_text_for_disabled_synonyms(string mode)
    {
        _configService.EncryptionMode.Returns(mode);

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.PreferPlainText));
    }

    [Test]
    public void GetEncryptionMode_should_return_prefer_encrypted_for_enabled()
    {
        _configService.EncryptionMode.Returns("enabled");

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.PreferEncrypted));
    }

    [Test]
    public void GetEncryptionMode_should_return_prefer_encrypted_for_unknown_value()
    {
        _configService.EncryptionMode.Returns("something_else");

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.PreferEncrypted));
    }

    [Test]
    public void GetEncryptionMode_should_return_prefer_encrypted_for_empty_string()
    {
        _configService.EncryptionMode.Returns("");

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.PreferEncrypted));
    }

    [Test]
    public void GetEncryptionMode_should_return_prefer_encrypted_for_null()
    {
        _configService.EncryptionMode.Returns((string)null);

        var result = InvokeGetEncryptionMode();

        Assert.That(result, Is.EqualTo(EncryptionMode.PreferEncrypted));
    }

    // HandleMessage tests

    [Test]
    public void HandleMessage_should_set_peer_interested_on_interested_message()
    {
        var conn = CreateTestConnection();
        conn.PeerInterested = false;
        conn.AmChoking = false;

        var message = new PeerMessage { Type = PeerMessageType.Interested };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PeerInterested, Is.True);
    }

    [Test]
    public void HandleMessage_should_unchoke_on_interested_when_choking()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.AmChoking = true;
        serverConn.PeerInterested = false;

        var message = new PeerMessage { Type = PeerMessageType.Interested };
        InvokeHandleMessage(serverConn, message);

        Assert.That(serverConn.AmChoking, Is.False);
        Assert.That(serverConn.PeerInterested, Is.True);

        // Verify unchoke message was sent
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Unchoke));
    }

    [Test]
    public void HandleMessage_should_not_send_unchoke_if_already_unchoking()
    {
        var conn = CreateTestConnection();
        conn.AmChoking = false;
        conn.PeerInterested = false;

        var message = new PeerMessage { Type = PeerMessageType.Interested };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.AmChoking, Is.False);
        Assert.That(conn.PeerInterested, Is.True);
    }

    [Test]
    public void HandleMessage_should_set_peer_not_interested()
    {
        var conn = CreateTestConnection();
        conn.PeerInterested = true;

        var message = new PeerMessage { Type = PeerMessageType.NotInterested };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PeerInterested, Is.False);
    }

    [Test]
    public void HandleMessage_serves_peer_request_when_only_the_download_pipeline_is_full()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.MaxPipelinedRequests = 10;
        serverConn.PendingRequestCount = 10;
        serverConn.IdleChance = 0.0;

        var payload = BuildRequestPayload(1, 0, 16384);
        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Request, Payload = payload });

        Assert.That(serverConn.PendingRequestCount, Is.EqualTo(10));
        clientConn.MessageReadTimeoutMs = 1000;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Piece));
    }

    [Test]
    public void HandleMessage_rejects_peer_request_when_incoming_queue_is_full()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.MaxPipelinedRequests = 1;
        serverConn.PendingRequestCount = 0;
        serverConn.IdleChance = 0.0;
        lock (serverConn.PendingIncomingRequests)
        {
            serverConn.PendingIncomingRequests.Add(new PeerRequest(0, 0, 16));
        }

        var payload = BuildRequestPayload(1, 0, 16384);
        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Request, Payload = payload });

        Assert.That(serverConn.PendingRequestCount, Is.EqualTo(0));
        clientConn.MessageReadTimeoutMs = 300;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandleMessage_cancel_for_unknown_request_does_not_shrink_download_pipeline()
    {
        var conn = CreateTestConnection();
        conn.PendingRequestCount = 7;

        for (var i = 0; i < 7; i++)
        {
            var payload = BuildRequestPayload(i, 0, 16384);
            InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Cancel, Payload = payload });
        }

        Assert.That(conn.PendingRequestCount, Is.EqualTo(7));
        Assert.That(conn.IncomingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_process_request_and_decrement_pending_count_on_fulfillment()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.MaxPipelinedRequests = 200;
        serverConn.PendingRequestCount = 0;
        serverConn.IdleChance = 0.0;

        var payload = BuildRequestPayload(0, 0, 16384);
        var message = new PeerMessage { Type = PeerMessageType.Request, Payload = payload };

        InvokeHandleMessage(serverConn, message);

        Assert.That(serverConn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_ignore_request_with_null_payload()
    {
        var conn = CreateTestConnection();
        conn.MaxPipelinedRequests = 200;
        conn.PendingRequestCount = 0;
        conn.IdleChance = 0.0;

        var message = new PeerMessage { Type = PeerMessageType.Request, Payload = null };

        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_ignore_request_with_short_payload()
    {
        var conn = CreateTestConnection();
        conn.MaxPipelinedRequests = 200;
        conn.PendingRequestCount = 0;
        conn.IdleChance = 0.0;

        var message = new PeerMessage { Type = PeerMessageType.Request, Payload = new byte[8] };

        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_ignore_unknown_message_types()
    {
        var conn = CreateTestConnection();
        conn.PeerInterested = false;

        var message = new PeerMessage { Type = PeerMessageType.Have };

        InvokeHandleMessage(conn, message);

        // Should not throw or change state
        Assert.That(conn.PeerInterested, Is.False);
    }

    [Test]
    public void HandleMessage_should_ignore_choke_message()
    {
        var conn = CreateTestConnection();

        var message = new PeerMessage { Type = PeerMessageType.Choke };

        Assert.DoesNotThrow(() => InvokeHandleMessage(conn, message));
    }

    [Test]
    public void HandleMessage_should_ignore_bitfield_message()
    {
        var conn = CreateTestConnection();

        var message = new PeerMessage { Type = PeerMessageType.Bitfield, Payload = new byte[] { 0xFF } };

        Assert.DoesNotThrow(() => InvokeHandleMessage(conn, message));
    }

    [Test]
    public void HandleMessage_should_ignore_cancel_message()
    {
        var conn = CreateTestConnection();

        var message = new PeerMessage { Type = PeerMessageType.Cancel };

        Assert.DoesNotThrow(() => InvokeHandleMessage(conn, message));
    }

    // HandlePieceRequest tests

    [Test]
    public void HandlePieceRequest_should_send_piece_for_valid_request()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(1, 0, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Piece));
        Assert.That(received.Payload, Is.Not.Null);

        // Verify index and begin in the piece payload
        var index = (received.Payload[0] << 24) | (received.Payload[1] << 16) |
                    (received.Payload[2] << 8) | received.Payload[3];
        var begin = (received.Payload[4] << 24) | (received.Payload[5] << 16) |
                    (received.Payload[6] << 8) | received.Payload[7];

        Assert.That(index, Is.EqualTo(1));
        Assert.That(begin, Is.EqualTo(0));
    }

    [Test]
    public void HandlePieceRequest_should_reject_zero_length()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, 0, 0);
        InvokeHandlePieceRequest(serverConn, payload);

        // Should not send anything - set a short timeout to verify
        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_negative_length()
    {
        var (clientConn, serverConn) = CreateTestPair();

        // -1 in two's complement: 0xFF FF FF FF
        var payload = BuildRequestPayload(0, 0, -1);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_length_exceeding_max_block_size()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, 0, 32769); // MaxBlockSize is 32768
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_accept_max_block_size()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, 0, 32768); // exactly MaxBlockSize
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Piece));
    }

    [Test]
    public void HandlePieceRequest_should_reject_negative_index()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(-1, 0, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_negative_begin()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, -1, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_high_bit_set_in_index()
    {
        var (clientConn, serverConn) = CreateTestPair();

        // int.MinValue = 0x80000000 — only the high bit set; reconstructed as a negative int
        // via (uint) shifts then (int) cast, caught by the index < 0 guard.
        var payload = BuildRequestPayload(int.MinValue, 0, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_high_bit_set_in_begin()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, int.MinValue, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_reject_high_bit_set_in_length()
    {
        var (clientConn, serverConn) = CreateTestPair();

        // int.MinValue as length: reconstructed as -2147483648, caught by length <= 0 guard.
        var payload = BuildRequestPayload(0, 0, int.MinValue);
        InvokeHandlePieceRequest(serverConn, payload);

        clientConn.MessageReadTimeoutMs = 200;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    [Test]
    public void HandlePieceRequest_should_send_reject_request_for_invalid_request_when_fast_extension_supported()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.SupportsFastExtension = true;
        clientConn.MessageReadTimeoutMs = 1000;

        // 1. Invalid length <= 0
        var payloadZeroLength = BuildRequestPayload(0, 0, 0);
        InvokeHandlePieceRequest(serverConn, payloadZeroLength);

        var rejectMsg = clientConn.ReceiveMessage();
        Assert.That(rejectMsg, Is.Not.Null);
        Assert.That(rejectMsg.Type, Is.EqualTo(PeerMessageType.RejectRequest));
        Assert.That(rejectMsg.Payload?.Length, Is.EqualTo(12));

        // 2. Invalid length > MaxBlockSize (32768)
        var payloadOverLength = BuildRequestPayload(0, 0, 32769);
        InvokeHandlePieceRequest(serverConn, payloadOverLength);

        rejectMsg = clientConn.ReceiveMessage();
        Assert.That(rejectMsg, Is.Not.Null);
        Assert.That(rejectMsg.Type, Is.EqualTo(PeerMessageType.RejectRequest));

        // 3. Invalid negative index
        var payloadNegIndex = BuildRequestPayload(-1, 0, 16384);
        InvokeHandlePieceRequest(serverConn, payloadNegIndex);

        rejectMsg = clientConn.ReceiveMessage();
        Assert.That(rejectMsg, Is.Not.Null);
        Assert.That(rejectMsg.Type, Is.EqualTo(PeerMessageType.RejectRequest));

        // 4. Invalid negative begin
        var payloadNegBegin = BuildRequestPayload(0, -1, 16384);
        InvokeHandlePieceRequest(serverConn, payloadNegBegin);

        rejectMsg = clientConn.ReceiveMessage();
        Assert.That(rejectMsg, Is.Not.Null);
        Assert.That(rejectMsg.Type, Is.EqualTo(PeerMessageType.RejectRequest));
    }

    [Test]
    public void HandlePieceRequest_should_encode_index_and_begin_in_response()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(42, 8192, 1024);
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);

        var index = (received.Payload[0] << 24) | (received.Payload[1] << 16) |
                    (received.Payload[2] << 8) | received.Payload[3];
        var begin = (received.Payload[4] << 24) | (received.Payload[5] << 16) |
                    (received.Payload[6] << 8) | received.Payload[7];

        Assert.That(index, Is.EqualTo(42));
        Assert.That(begin, Is.EqualTo(8192));
    }

    [Test]
    public void HandlePieceRequest_should_send_correct_payload_size()
    {
        var (clientConn, serverConn) = CreateTestPair();
        const int requestedLength = 4096;

        var payload = BuildRequestPayload(0, 0, requestedLength);
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);

        // Payload = 8 bytes (index + begin) + requestedLength
        Assert.That(received.Payload.Length, Is.EqualTo(8 + requestedLength));
    }

    [Test]
    public void HandlePieceRequest_should_accept_standard_16kb_block()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, 0, 16384); // standard 16KB
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Piece));
    }

    [Test]
    public void HandlePieceRequest_should_accept_single_byte_length()
    {
        var (clientConn, serverConn) = CreateTestPair();

        var payload = BuildRequestPayload(0, 0, 1);
        InvokeHandlePieceRequest(serverConn, payload);

        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Not.Null);
        Assert.That(received.Type, Is.EqualTo(PeerMessageType.Piece));
        Assert.That(received.Payload.Length, Is.EqualTo(9)); // 8 header + 1
    }

    // ValidateInfoHash tests

    [Test]
    public void ValidateInfoHash_should_return_true_for_matching_hash()
    {
        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent { InfoHash = infoHash };
        var infoHashBytes = Convert.FromHexString(infoHash);
        var skeyHash = MseKeyDerivation.DeriveKey(infoHashBytes, System.Text.Encoding.ASCII.GetBytes("req2"));

        _mseSkeyRegistry.TryMatchTorrent(skeyHash, out Arg.Any<Torrent>()).Returns(x =>
        {
            x[1] = torrent;
            return true;
        });

        var result = InvokeValidateInfoHash(skeyHash);

        Assert.That(result, Is.True);
        _mseSkeyRegistry.Received(1).TryMatchTorrent(skeyHash, out Arg.Any<Torrent>());
    }

    [Test]
    public void ValidateInfoHash_should_assign_matched_infohash_and_torrent_to_connection()
    {
        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent { InfoHash = infoHash };
        var infoHashBytes = Convert.FromHexString(infoHash);
        var skeyHash = MseKeyDerivation.DeriveKey(infoHashBytes, System.Text.Encoding.ASCII.GetBytes("req2"));

        _mseSkeyRegistry.TryMatchTorrent(skeyHash, out Arg.Any<Torrent>()).Returns(x =>
        {
            x[1] = torrent;
            return true;
        });

        var (clientConn, serverConn) = CreateTestPair();
        using (clientConn)
        using (serverConn)
        {
            var result = InvokeValidateInfoHash(skeyHash, serverConn);

            Assert.That(result, Is.True);
            Assert.That(serverConn.InfoHash, Is.EqualTo(infoHash));
            Assert.That(serverConn.MatchedTorrent, Is.SameAs(torrent));
        }
    }

    [Test]
    public void ValidateInfoHash_should_return_false_for_non_matching_hash()
    {
        var wrongHash = new byte[20];
        _mseSkeyRegistry.TryMatchTorrent(wrongHash, out Arg.Any<Torrent>()).Returns(false);

        var result = InvokeValidateInfoHash(wrongHash);

        Assert.That(result, Is.False);
        _mseSkeyRegistry.Received(1).TryMatchTorrent(wrongHash, out Arg.Any<Torrent>());
    }

    [Test]
    public void ValidateInfoHash_should_return_false_when_no_torrents()
    {
        var skeyHash = new byte[20];
        _mseSkeyRegistry.TryMatchTorrent(skeyHash, out Arg.Any<Torrent>()).Returns(false);

        var result = InvokeValidateInfoHash(skeyHash);

        Assert.That(result, Is.False);
        _mseSkeyRegistry.Received(1).TryMatchTorrent(skeyHash, out Arg.Any<Torrent>());
    }

    [Test]
    public void ValidateInfoHash_should_use_skey_registry_for_matching()
    {
        var torrent2 = new Torrent { InfoHash = "A1A2A3A4A5A6A7A8A9A0B1B2B3B4B5B6B7B8B9B0" };
        var infoHashBytes = Convert.FromHexString(torrent2.InfoHash);
        var skeyHash = MseKeyDerivation.DeriveKey(infoHashBytes, System.Text.Encoding.ASCII.GetBytes("req2"));

        _mseSkeyRegistry.TryMatchTorrent(skeyHash, out Arg.Any<Torrent>()).Returns(x =>
        {
            x[1] = torrent2;
            return true;
        });

        var result = InvokeValidateInfoHash(skeyHash);

        Assert.That(result, Is.True);
        _mseSkeyRegistry.Received(1).TryMatchTorrent(skeyHash, out Arg.Any<Torrent>());
    }

    [Test]
    public void ValidateInfoHash_unknown_skey_does_not_scan_every_torrent()
    {
        var scans = 0;
        _torrentService.GetAll().Returns(_ =>
        {
            scans++;
            return Enumerable.Range(0, 50).Select(i => new Torrent { InfoHash = i.ToString("x40") }).ToList();
        });

        var skeyHash = new byte[20];
        _mseSkeyRegistry.TryMatchTorrent(skeyHash, out Arg.Any<Torrent>()).Returns(false);

        var result = InvokeValidateInfoHash(skeyHash);

        Assert.That(result, Is.False);
        Assert.That(scans, Is.EqualTo(0));
    }

    [Test]
    public void GetCachedTorrent_miss_does_not_scan_every_torrent_and_is_negative_cached()
    {
        var scans = 0;
        _torrentService.GetAll().Returns(_ =>
        {
            scans++;
            return new List<Torrent>();
        });
        _torrentService.GetByInfoHash("missing").Returns((Torrent)null);

        Assert.That(InvokeGetCachedTorrent("missing"), Is.Null);
        Assert.That(InvokeGetCachedTorrent("missing"), Is.Null);

        Assert.That(scans, Is.EqualTo(0));
        _torrentService.Received(1).GetByInfoHash("missing");
    }

    private Torrent InvokeGetCachedTorrent(string infoHash)
    {
        var method = typeof(PeerServer).GetMethod(
            "GetCachedTorrent",
            BindingFlags.NonPublic | BindingFlags.Instance);
        return (Torrent)method.Invoke(_server, new object[] { infoHash });
    }

    // HandleMessage idle chance tests

    [Test]
    public void HandleMessage_should_send_keepalive_when_idle_chance_is_1()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.MaxPipelinedRequests = 200;
        serverConn.PendingRequestCount = 0;
        serverConn.IdleChance = 1.0; // Always trigger idle chance

        var payload = BuildRequestPayload(0, 0, 16384);
        var message = new PeerMessage { Type = PeerMessageType.Request, Payload = payload };

        InvokeHandleMessage(serverConn, message);

        // PendingRequestCount must not increment - idle path was taken instead
        Assert.That(serverConn.PendingRequestCount, Is.EqualTo(0));

        // Server sent a keep-alive (4 zero bytes) - ReceiveMessage returns null for keep-alive
        clientConn.MessageReadTimeoutMs = 1000;
        var received = clientConn.ReceiveMessage();
        Assert.That(received, Is.Null);
    }

    // RunListenerAsync tests

    private Task InvokeRunListenerAsync(CancellationToken ct, PeerServer server = null)
    {
        var target = server ?? _server;
        var method = typeof(PeerServer).GetMethod(
            "RunListenerAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        return (Task)method.Invoke(target, new object[] { ct });
    }

    private Task InvokeRunPeerContactLoopAsync(CancellationToken ct)
    {
        var method = typeof(PeerServer).GetMethod(
            "RunPeerContactLoopAsync",
            BindingFlags.NonPublic | BindingFlags.Instance);
        return (Task)method.Invoke(_server, new object[] { ct });
    }

    [Test]
    public async Task RunListenerAsync_should_return_when_port_already_in_use()
    {
        // Occupy a port so RunListenerAsync fails to bind the same address:port
        var occupied = new TcpListener(IPAddress.Any, 0);
        occupied.Start();
        _listeners.Add(occupied);
        var port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        _configService.ListeningPort.Returns(port);

        // Should return quickly due to SocketException, well before the 5s deadline
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await InvokeRunListenerAsync(cts.Token);

        Assert.Pass();
    }

    [Test]
    public async Task RunListenerAsync_should_stop_cleanly_when_cancelled()
    {
        _configService.ListeningPort.Returns(0); // OS picks a free port

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await InvokeRunListenerAsync(cts.Token);

        Assert.Pass();
    }

    // RunPeerContactLoopAsync tests

    [Test]
    public async Task RunPeerContactLoopAsync_should_stop_cleanly_when_cancelled()
    {
        _configService.PeerContactIntervalSeconds.Returns(1);
        _torrentService.GetAll().Returns(new System.Collections.Generic.List<Torrent>());

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
        await InvokeRunPeerContactLoopAsync(cts.Token);

        Assert.Pass();
    }

    [Test]
    public async Task RunPeerContactLoopAsync_should_query_torrents_each_cycle()
    {
        _configService.PeerContactIntervalSeconds.Returns(1);
        _torrentService.GetAll().Returns(new System.Collections.Generic.List<Torrent>
        {
            new Torrent { Status = TorrentStatus.Seeding, InfoHash = "abc123" },
            new Torrent { Status = TorrentStatus.Downloading, InfoHash = "def456" }
        });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await InvokeRunPeerContactLoopAsync(cts.Token);

        _torrentService.Received().GetAll();
    }

    // HandleConnection tests

    private void InvokeHandleConnection(TcpClient serverTcp, CancellationToken ct)
    {
        var method = typeof(PeerServer).GetMethod(
            "HandleConnection",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(TcpClient), typeof(CancellationToken) },
            null);
        method.Invoke(_server, new object[] { serverTcp, ct });
    }

    private static (TcpClient ClientTcp, TcpClient ServerTcp) CreateRawTcpPair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var clientTcp = new TcpClient();
        clientTcp.Connect(IPAddress.Loopback, port);
        var serverTcp = listener.AcceptTcpClient();
        listener.Stop();

        return (clientTcp, serverTcp);
    }

    [Test]
    public void HandleConnection_should_return_when_encryption_negotiation_fails()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        // Close client before sending any bytes so server reads 0 bytes on first read
        clientTcp.Close();

        using var cts = new CancellationTokenSource();
        // HandleConnection disposes serverTcp internally via PeerConnection.Dispose()
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));
    }

    [Test]
    public void HandleConnection_should_return_when_handshake_fails()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        // Send byte 0x13 to pass the BT-handshake detection path in NegotiateEncryptionIncoming,
        // then close so ReceiveHandshake gets EOF after just 1 byte
        var stream = clientTcp.GetStream();
        stream.WriteByte(0x13);
        stream.Flush();
        clientTcp.Close();

        using var cts = new CancellationTokenSource();
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));
    }

    [Test]
    public void HandleConnection_should_return_for_unknown_info_hash()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        // Send a complete valid BT handshake so NegotiateEncryptionIncoming and ReceiveHandshake
        // both succeed, then HandleConnection looks up the torrent and finds nothing
        var handshake = BuildBtHandshake(
            "0102030405060708091011121314151617181920",
            "-SD0001-012345678901");
        var stream = clientTcp.GetStream();
        stream.Write(handshake, 0, handshake.Length);
        stream.Flush();

        _torrentService.GetAll().Returns(new System.Collections.Generic.List<Torrent>());

        using var cts = new CancellationTokenSource();
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));
    }

    [Test]
    [CancelAfter(5000)]
    public void HandleConnection_should_reject_inbound_connection_cleanly_when_quota_exceeded()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            PieceCount = 10,
            PieceLength = 16384,
            Name = "Test"
        };
        _torrentService.GetAll().Returns(new List<Torrent> { torrent });
        _torrentService.GetByInfoHash(infoHash).Returns(torrent);

        _connectionManager.TryReserveSlot(infoHash, true, out Arg.Any<IConnectionReservation>())
            .Returns(x =>
            {
                x[2] = null;
                return false;
            });

        var handshake = BuildBtHandshake(infoHash, "-SD0001-012345678901");
        var stream = clientTcp.GetStream();
        stream.Write(handshake, 0, handshake.Length);
        stream.Flush();

        using var cts = new CancellationTokenSource();
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));

        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _connectionManager.DidNotReceive().TryAdd(Arg.Any<PeerConnection>(), Arg.Any<IConnectionReservation>());
        _connectionManager.DidNotReceive().Remove(Arg.Any<PeerConnection>());
    }

    [Test]
    [CancelAfter(5000)]
    public void HandleConnection_should_exit_immediately_when_peer_disconnects_eof()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            PieceCount = 10,
            PieceLength = 16384,
            Name = "Test"
        };
        _torrentService.GetAll().Returns(new List<Torrent> { torrent });
        _torrentService.GetByInfoHash(infoHash).Returns(torrent);

        var handshake = BuildBtHandshake(infoHash, "-SD0001-012345678901");
        var stream = clientTcp.GetStream();
        stream.Write(handshake, 0, handshake.Length);
        stream.Flush();

        // Remote peer closes the TCP connection immediately after handshake
        clientTcp.Close();

        using var cts = new CancellationTokenSource();
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));
        _connectionManager.Received().Remove(Arg.Any<PeerConnection>());
    }

    [Test]
    [CancelAfter(5000)]
    public void HandleConnection_inbound_MSE_handshake_should_validate_using_registry_and_match_torrent()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            PieceCount = 10,
            PieceLength = 16384,
            Name = "MseTestTorrent"
        };

        var infoHashBytes = Convert.FromHexString(infoHash);
        var skeyHash = MseKeyDerivation.DeriveKey(infoHashBytes, Encoding.ASCII.GetBytes("req2"));

        _mseSkeyRegistry.TryMatchTorrent(Arg.Is<byte[]>(b => b.SequenceEqual(skeyHash)), out Arg.Any<Torrent>()).Returns(x =>
        {
            x[1] = torrent;
            return true;
        });

        _configService.EncryptionMode.Returns("enabled");

        var clientTask = Task.Run(() =>
        {
            var outgoing = new MseHandshake(infoHashBytes, EncryptionMode.RequireEncrypted);
            var stream = clientTcp.GetStream();
            var encStream = outgoing.NegotiateOutgoing(stream);
            var handshake = BuildBtHandshake(infoHash, "-SD0001-012345678901");
            encStream.Write(handshake, 0, handshake.Length);
            encStream.Flush();
            clientTcp.Close();
        });

        using var cts = new CancellationTokenSource();
        Assert.DoesNotThrow(() => InvokeHandleConnection(serverTcp, cts.Token));

        clientTask.Wait(TimeSpan.FromSeconds(5));

        _mseSkeyRegistry.Received().TryMatchTorrent(Arg.Is<byte[]>(b => b.SequenceEqual(skeyHash)), out Arg.Any<Torrent>());
        _connectionManager.Received().Remove(Arg.Any<PeerConnection>());
    }

    private void InvokeHandlePeerSession(PeerConnection connection, Torrent torrent)
    {
        var method = typeof(PeerServer).GetMethod(
            "HandlePeerSession",
            BindingFlags.NonPublic | BindingFlags.Instance);
        method.Invoke(_server, new object[] { connection, torrent });
    }

    [Test]
    [CancelAfter(5000)]
    public void HandlePeerSession_should_exit_immediately_when_peer_disconnects_eof()
    {
        var (client, server) = CreateTestPair();
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            PieceCount = 10,
            PieceLength = 16384,
            Name = "Test"
        };

        _connectionManager.Add(server);
        client.Dispose();

        Assert.DoesNotThrow(() => InvokeHandlePeerSession(server, torrent));
        _connectionManager.Received().Remove(server);
        Assert.That(server.IsConnected, Is.False);
    }

    private static byte[] BuildBtHandshake(string infoHash, string peerId)
    {
        var buf = new byte[68];
        buf[0] = 19;
        System.Text.Encoding.ASCII.GetBytes("BitTorrent protocol", 0, 19, buf, 1);
        var hashBytes = Convert.FromHexString(infoHash);
        Array.Copy(hashBytes, 0, buf, 28, 20);
        System.Text.Encoding.ASCII.GetBytes(peerId.PadRight(20)[..20], 0, 20, buf, 48);
        return buf;
    }

    // Helper to build big-endian request payloads (index, begin, length)

    private (PeerConnection Client, PeerConnection Server) CreateTestPair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);

        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var clientTcp = new TcpClient();
        clientTcp.Connect(IPAddress.Loopback, port);
        var serverTcp = listener.AcceptTcpClient();
        listener.Stop();

        var clientConn = new PeerConnection(clientTcp);
        var serverConn = new PeerConnection(serverTcp);
        _connections.Add(clientConn);
        _connections.Add(serverConn);
        return (clientConn, serverConn);
    }

    private static byte[] BuildRequestPayload(int index, int begin, int length)
    {
        var payload = new byte[12];
        payload[0] = (byte)(index >> 24);
        payload[1] = (byte)(index >> 16);
        payload[2] = (byte)(index >> 8);
        payload[3] = (byte)index;
        payload[4] = (byte)(begin >> 24);
        payload[5] = (byte)(begin >> 16);
        payload[6] = (byte)(begin >> 8);
        payload[7] = (byte)begin;
        payload[8] = (byte)(length >> 24);
        payload[9] = (byte)(length >> 16);
        payload[10] = (byte)(length >> 8);
        payload[11] = (byte)length;
        return payload;
    }

    // RunListenerAsync and ExecuteAsync loop-body tests

    [Test]
    public async Task ExecuteAsync_starts_and_exits_on_cancellation()
    {
        _torrentService.GetAll().Returns(new List<Torrent>());
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await _server.StartAsync(cts.Token);
        await Task.Delay(400);
        Assert.That(cts.IsCancellationRequested, Is.True);
    }

    [Test]
    [CancelAfter(10000)]
    public async Task ExecuteAsync_contact_loop_queries_torrents()
    {
        _configService.PeerContactIntervalSeconds.Returns(1);
        _torrentService.GetAll().Returns(new List<Torrent>());
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        await _server.StartAsync(cts.Token);
        await Task.Delay(3500);

        _torrentService.Received().GetAll();
    }

    [Test]
    public void ConnectToPeer_should_fallback_to_tcp_when_utp_fails_and_tcp_fallback_enabled()
    {
        var utpManager = Substitute.For<IUtpManager>();
        utpManager.IsEnabled.Returns(true);
        utpManager.TcpFallbackEnabled.Returns(true);

        var mockUtp = Substitute.For<IUtpConnection>();
        mockUtp.IsConnected.Returns(false);
        utpManager.CreateConnection().Returns(mockUtp);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var tcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;

        var serverWithUtp = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = tcpPort,
            Source = "tracker"
        };

        TcpClient acceptedClient = null;
        var acceptTask = Task.Run(() =>
        {
            acceptedClient = listener.AcceptTcpClient();
            _clients.Add(acceptedClient);
            var stream = acceptedClient.GetStream();

            var hashBytes = Convert.FromHexString(torrent.InfoHash);
            var expectedSkeyHash = MseKeyDerivation.DeriveKey(hashBytes, Encoding.ASCII.GetBytes("req2"));
            var incomingHandshake = new MseHandshake(hashBytes, EncryptionMode.PreferPlainText);
            var negotiatedStream = incomingHandshake.NegotiateIncoming(stream, h => System.Linq.Enumerable.SequenceEqual(h, expectedSkeyHash));

            // Receive handshake from PeerServer
            var buf = new byte[68];
            var readTotal = 0;
            while (readTotal < 68)
            {
                var r = negotiatedStream.Read(buf, readTotal, 68 - readTotal);
                if (r <= 0) break;
                readTotal += r;
            }

            // Send handshake response
            var response = new byte[68];
            response[0] = 19;
            Encoding.ASCII.GetBytes("BitTorrent protocol", 0, 19, response, 1);
            Array.Copy(hashBytes, 0, response, 28, 20);
            Encoding.ASCII.GetBytes("-SD1000-000000000000", 0, 20, response, 48);
            negotiatedStream.Write(response, 0, 68);
            negotiatedStream.Flush();
        });

        var connectMethod = typeof(PeerServer).GetMethod("ConnectToPeer", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var connectTask = (Task)connectMethod.Invoke(serverWithUtp, new object[] { torrent, candidate })!;

        Assert.That(acceptTask.Wait(TimeSpan.FromSeconds(5)), Is.True);

        for (var i = 0; i < 150; i++)
        {
            if (_connectionManager.ReceivedCalls().Any(c => c.GetMethodInfo().Name == nameof(IConnectionManager.Add))) break;
            Thread.Sleep(20);
        }

        if (connectTask.IsFaulted)
        {
            throw connectTask.Exception!;
        }

        _connectionManager.Received().Add(Arg.Any<PeerConnection>());

        try
        {
            acceptedClient?.Close();
            serverWithUtp.Dispose();
        }
        catch
        {
            // Best-effort test cleanup
        }
    }

    private IPAddress InvokeGetBindAddress(PeerServer server = null)
    {
        var target = server ?? _server;
        var method = typeof(PeerServer).GetMethod(
            "GetBindAddress",
            BindingFlags.NonPublic | BindingFlags.Instance) ??
            typeof(PeerServer).GetMethod(
            "GetListenAddress",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        return (IPAddress)method.Invoke(target, Array.Empty<object>());
    }

    private static void InvokeConnectToPeer(PeerServer server, Torrent torrent, DiscoveredPeer candidate)
    {
        var method = typeof(PeerServer).GetMethod(
            "ConnectToPeer",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)method.Invoke(server, new object[] { torrent, candidate })!;
        task.GetAwaiter().GetResult();
    }

    private static void InvokeConnectToDiscoveredPeers(PeerServer server, Torrent torrent, CancellationToken stoppingToken)
    {
        var method = typeof(PeerServer).GetMethod(
            "ConnectToDiscoveredPeers",
            BindingFlags.NonPublic | BindingFlags.Instance)!;
        method.Invoke(server, new object[] { torrent, stoppingToken });
    }

    [Test]
    public void GetBindAddress_should_return_null_when_dedicated_interface_is_unplumbed()
    {
        _configService.BindInterface.Returns("tun0");
        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        var address = InvokeGetBindAddress(server);

        Assert.That(address, Is.Null);
        Assert.That(address, Is.Not.EqualTo(IPAddress.Any));
        Assert.That(address, Is.Not.EqualTo(IPAddress.IPv6Any));
        server.Dispose();
    }

    [Test]
    public void GetBindAddress_should_return_interface_ip_when_dedicated_interface_is_plumbed()
    {
        _configService.BindInterface.Returns("tun0");
        var expectedIp = IPAddress.Parse("10.8.0.2");
        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(AddressFamily.InterNetwork).Returns(expectedIp);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        var address = InvokeGetBindAddress(server);

        Assert.That(address, Is.EqualTo(expectedIp));
        server.Dispose();
    }

    [Test]
    public void GetBindAddress_should_return_any_when_bind_interface_is_any()
    {
        _configService.BindInterface.Returns("Any");
        _configService.EnableIPv6.Returns(false);

        var address = InvokeGetBindAddress(_server);

        Assert.That(address, Is.EqualTo(IPAddress.Any));
    }

    [Test]
    public void GetBindAddress_should_return_ipv6_any_when_ipv6_enabled_and_interface_is_any()
    {
        _configService.BindInterface.Returns("");
        _configService.EnableIPv6.Returns(true);

        var address = InvokeGetBindAddress(_server);

        Assert.That(address, Is.EqualTo(IPAddress.IPv6Any));
    }

    [Test]
    [CancelAfter(5000)]
    public async Task RunListenerAsync_should_defer_binding_when_interface_is_unplumbed()
    {
        _configService.BindInterface.Returns("tun0");
        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await InvokeRunListenerAsync(cts.Token, server);

        Assert.That(server.ListenerSocket, Is.Null);
        server.Dispose();
    }

    [Test]
    [CancelAfter(10000)]
    public async Task RunListenerAsync_should_bind_to_interface_ip_when_vpn_restored_event_fires()
    {
        _configService.BindInterface.Returns("tun0");
        _configService.ListeningPort.Returns(0);

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        using var cts = new CancellationTokenSource();
        var listenerTask = InvokeRunListenerAsync(cts.Token, server);

        // Initially deferred, socket should not be bound
        await Task.Delay(100);
        Assert.That(server.ListenerSocket, Is.Null);

        // Simulate VPN interface coming online
        vpnService.GetVpnInterfaceIpAddress(AddressFamily.InterNetwork).Returns(IPAddress.Loopback);
        vpnService.VpnRestored += Raise.Event<Action<string>>("tun0");

        // Wait for listener to bind
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (server.ListenerSocket == null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Not.Null);
        var boundEndpoint = (IPEndPoint)server.ListenerSocket.LocalEndPoint!;
        Assert.That(boundEndpoint.Address, Is.EqualTo(IPAddress.Loopback));

        await cts.CancelAsync();
        try
        {
            await listenerTask;
        }
        catch (OperationCanceledException)
        {
        }

        server.Dispose();
    }

    [Test]
    [CancelAfter(10000)]
    public async Task Handle_VpnInterfaceRestoredEvent_should_rebind_listener()
    {
        _configService.BindInterface.Returns("tun0");
        _configService.ListeningPort.Returns(0);

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        using var cts = new CancellationTokenSource();
        var listenerTask = InvokeRunListenerAsync(cts.Token, server);

        await Task.Delay(100);
        Assert.That(server.ListenerSocket, Is.Null);

        vpnService.GetVpnInterfaceIpAddress(AddressFamily.InterNetwork).Returns(IPAddress.Loopback);
        server.Handle(new VpnInterfaceRestoredEvent("tun0"));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (server.ListenerSocket == null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Not.Null);
        var boundEndpoint = (IPEndPoint)server.ListenerSocket.LocalEndPoint!;
        Assert.That(boundEndpoint.Address, Is.EqualTo(IPAddress.Loopback));

        await cts.CancelAsync();
        try
        {
            await listenerTask;
        }
        catch (OperationCanceledException)
        {
        }

        server.Dispose();
    }

    [Test]
    [CancelAfter(10000)]
    public async Task Handle_VpnRestoredEvent_should_rebind_listener()
    {
        _configService.BindInterface.Returns("tun0");
        _configService.ListeningPort.Returns(0);

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        using var cts = new CancellationTokenSource();
        var listenerTask = InvokeRunListenerAsync(cts.Token, server);

        await Task.Delay(100);
        Assert.That(server.ListenerSocket, Is.Null);

        vpnService.GetVpnInterfaceIpAddress(AddressFamily.InterNetwork).Returns(IPAddress.Loopback);
        server.Handle(new VpnRestoredEvent("tun0"));

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (server.ListenerSocket == null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Not.Null);
        var boundEndpoint = (IPEndPoint)server.ListenerSocket.LocalEndPoint!;
        Assert.That(boundEndpoint.Address, Is.EqualTo(IPAddress.Loopback));

        await cts.CancelAsync();
        try
        {
            await listenerTask;
        }
        catch (OperationCanceledException)
        {
        }

        server.Dispose();
    }

    [Test]
    [CancelAfter(10000)]
    public async Task OnVpnDropped_should_stop_listener_when_dedicated_interface_configured()
    {
        _configService.BindInterface.Returns("tun0");
        _configService.ListeningPort.Returns(0);

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(AddressFamily.InterNetwork).Returns(IPAddress.Loopback);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        using var cts = new CancellationTokenSource();
        var listenerTask = InvokeRunListenerAsync(cts.Token, server);

        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (server.ListenerSocket == null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Not.Null);

        // Drop VPN
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);
        vpnService.VpnDropped += Raise.Event<Action<string>>("tun0");

        deadline = DateTime.UtcNow.AddSeconds(3);
        while (server.ListenerSocket != null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Null);

        await cts.CancelAsync();
        try
        {
            await listenerTask;
        }
        catch (OperationCanceledException)
        {
        }

        server.Dispose();
    }

    [Test]
    public void ConnectToPeer_should_fail_closed_when_dedicated_interface_is_unplumbed()
    {
        _configService.BindInterface.Returns("tun0");

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = 5000,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);

        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);

        server.Dispose();
    }

    [Test]
    public void ConnectToPeer_should_abort_connection_when_candidate_is_blocklisted()
    {
        _configService.BlocklistEnabled.Returns(true);

        var blocklistService = Substitute.For<IPeerBlocklistSyncService>();
        blocklistService.IsBlocked(Arg.Any<IPAddress>()).Returns(true);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            blocklistService: blocklistService);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "198.51.100.1",
            Port = 5000,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);

        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);

        server.Dispose();
    }

    [Test]
    public void HandleMessage_should_use_supplied_torrent_without_calling_GetAll()
    {
        var conn = CreateTestConnection();
        conn.InfoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = conn.InfoHash,
            PieceCount = 10
        };

        var message = new PeerMessage { Type = PeerMessageType.Choke };
        InvokeHandleMessage(conn, message, torrent);

        _torrentService.DidNotReceive().GetAll();
        _torrentService.DidNotReceive().GetByInfoHash(Arg.Any<string>());
    }

    [Test]
    public void HandleMessage_should_use_cached_torrent_without_calling_GetAll()
    {
        var conn = CreateTestConnection();
        conn.InfoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = conn.InfoHash,
            PieceCount = 10
        };

        _torrentService.GetByInfoHash(conn.InfoHash).Returns(torrent);

        var message1 = new PeerMessage { Type = PeerMessageType.Choke };
        var message2 = new PeerMessage { Type = PeerMessageType.Choke };

        // First message resolves from service and populates cache
        InvokeHandleMessage(conn, message1);

        // Second message uses in-memory cache
        InvokeHandleMessage(conn, message2);

        _torrentService.DidNotReceive().GetAll();
        _torrentService.Received(1).GetByInfoHash(conn.InfoHash);
    }

    [Test]
    public void TorrentUpdatedEvent_should_update_cached_torrent()
    {
        var infoHash = "0102030405060708091011121314151617181920";
        var torrent1 = new Torrent { Id = 1, InfoHash = infoHash, Name = "Original" };
        var torrent2 = new Torrent { Id = 1, InfoHash = infoHash, Name = "Updated" };

        _torrentService.GetByInfoHash(infoHash).Returns(torrent1, torrent2);

        var conn = CreateTestConnection();
        conn.InfoHash = infoHash;

        InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Choke });
        _torrentService.Received(1).GetByInfoHash(infoHash);

        _server.Handle(new TorrentUpdatedEvent(torrent2));

        // After update event, cache is updated with torrent2 so GetByInfoHash is not called again
        InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Choke });
        _torrentService.Received(1).GetByInfoHash(infoHash);
    }

    [Test]
    public void TorrentDeletedEvent_should_evict_cached_torrent()
    {
        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent { Id = 1, InfoHash = infoHash };

        _torrentService.GetByInfoHash(infoHash).Returns(torrent);

        var conn = CreateTestConnection();
        conn.InfoHash = infoHash;

        InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Choke });
        _torrentService.Received(1).GetByInfoHash(infoHash);

        _server.Handle(new TorrentDeletedEvent(1, torrent));

        // After deletion event, cache is cleared so next message triggers GetByInfoHash again
        InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Choke });
        _torrentService.Received(2).GetByInfoHash(infoHash);
    }

    [Test]
    public void TorrentDeletedEvent_should_clear_piece_cache_for_deleted_torrent()
    {
        var mockPieceCache = Substitute.For<IPieceCache>();
        _server.PieceCache = mockPieceCache;

        var torrent = new Torrent { Id = 42, InfoHash = "0102030405060708091011121314151617181920" };
        _server.Handle(new TorrentDeletedEvent(42, torrent));

        mockPieceCache.Received(1).ClearTorrent(42);
    }

    [Test]
    public void OnTorrentCompleted_should_clear_piece_cache_for_completed_torrent()
    {
        var mockPieceCache = Substitute.For<IPieceCache>();
        _server.PieceCache = mockPieceCache;

        var torrent = new Torrent { Id = 42, InfoHash = "0102030405060708091011121314151617181920" };
        _server.OnTorrentCompleted(torrent);

        mockPieceCache.Received(1).ClearTorrent(42);
    }

    [Test]
    public void Disconnecting_peer_evicts_ip_entry_from_connectionsPerIp_when_count_reaches_zero()
    {
        var dict = GetConnectionsPerIp();
        var clientIp = "192.168.1.50";
        dict[clientIp] = 1;

        InvokeDecrementConnectionCount(clientIp);

        Assert.That(dict.ContainsKey(clientIp), Is.False);
        Assert.That(dict.Count, Is.EqualTo(0));
    }

    [Test]
    public void Multiple_connections_from_same_ip_evicts_only_when_all_connections_close()
    {
        var dict = GetConnectionsPerIp();
        var clientIp = "10.0.0.1";
        dict[clientIp] = 2;

        InvokeDecrementConnectionCount(clientIp);

        Assert.That(dict.ContainsKey(clientIp), Is.True);
        Assert.That(dict[clientIp], Is.EqualTo(1));

        InvokeDecrementConnectionCount(clientIp);

        Assert.That(dict.ContainsKey(clientIp), Is.False);
        Assert.That(dict.Count, Is.EqualTo(0));
    }

    [Test]
    public void Exception_during_connection_initialization_releases_and_evicts_ip_reservation()
    {
        _configService.BindInterface.Returns("tun0");

        var vpnService = Substitute.For<IVpnKillSwitchService>();
        vpnService.GetVpnInterfaceIpAddress(Arg.Any<AddressFamily>()).Returns((IPAddress)null);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnService);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "192.168.1.99",
            Port = 5000,
            Source = "tracker"
        };

        var dict = GetConnectionsPerIp(server);

        InvokeConnectToPeer(server, torrent, candidate);

        // Fail-closed occurred during connection initialization; verify IP reservation was evicted
        Assert.That(dict.ContainsKey(candidate.Ip), Is.False);
        Assert.That(dict.Count, Is.EqualTo(0));

        server.Dispose();
    }

    [Test]
    public void ConnectToPeer_when_exceeding_max_connections_per_ip_evicts_reservation()
    {
        _configService.MaxConnectionsPerIp.Returns(1);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "192.168.1.200",
            Port = 5000,
            Source = "tracker"
        };

        var dict = GetConnectionsPerIp();
        dict[candidate.Ip] = 1;

        InvokeConnectToPeer(_server, torrent, candidate);

        // Exceeded limit: count remains 1 and is not leaked higher
        Assert.That(dict[candidate.Ip], Is.EqualTo(1));

        InvokeDecrementConnectionCount(candidate.Ip);
        Assert.That(dict.ContainsKey(candidate.Ip), Is.False);
    }

    [Test]
    public async Task Inbound_connections_acquire_and_release_half_open_semaphore_during_handshake_phase()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var halfOpen = GetHalfOpenSemaphore();
        var initialCount = halfOpen.CurrentCount;

        var infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            PieceCount = 10,
            PieceLength = 16384,
            Name = "Test"
        };
        _torrentService.GetAll().Returns(new List<Torrent> { torrent });
        _torrentService.GetByInfoHash(infoHash).Returns(torrent);

        using var cts = new CancellationTokenSource();
        var processTask = InvokeProcessIncomingClientAsync(serverTcp, cts.Token);

        // Allow server to accept and acquire semaphores, entering handshake negotiation
        for (var i = 0; i < 50 && halfOpen.CurrentCount == initialCount; i++)
        {
            await Task.Delay(10);
        }

        // Permit should be acquired during the handshake phase
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(initialCount - 1));

        // Now client sends handshake to complete verification
        var handshake = BuildBtHandshake(infoHash, "-SD0001-012345678901");
        var stream = clientTcp.GetStream();
        await stream.WriteAsync(handshake.AsMemory());
        await stream.FlushAsync();

        // Once handshake verification succeeds, half-open permit must be released immediately
        for (var i = 0; i < 50 && halfOpen.CurrentCount < initialCount; i++)
        {
            await Task.Delay(10);
        }

        Assert.That(halfOpen.CurrentCount, Is.EqualTo(initialCount));

        // Terminate connection to exit session loop
        clientTcp.Close();
        await cts.CancelAsync();
        try
        {
            await processTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    public async Task Accepted_client_with_null_remote_endpoint_is_disposed_cleanly_without_throwing()
    {
        var client = new TcpClient();
        _clients.Add(client);

        var halfOpen = GetHalfOpenSemaphore();
        var initialCount = halfOpen.CurrentCount;
        var dict = GetConnectionsPerIp();

        using var cts = new CancellationTokenSource();
        await Assert.DoesNotThrowAsync(async () => await InvokeProcessIncomingClientAsync(client, cts.Token));

        // Should return gracefully without leaking half-open permits or IP entries
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(initialCount));
        Assert.That(dict.Count, Is.EqualTo(0));
    }

    [Test]
    public async Task ProcessIncomingClientAsync_should_reject_blocklisted_client_ip()
    {
        _configService.BlocklistEnabled.Returns(true);
        var blocklistService = Substitute.For<IPeerBlocklistSyncService>();
        blocklistService.IsBlocked(Arg.Any<IPAddress>()).Returns(true);

        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            blocklistService: blocklistService);

        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);
        _clients.Add(serverTcp);

        using var cts = new CancellationTokenSource();
        await InvokeProcessIncomingClientAsync(serverTcp, cts.Token, server);

        Assert.That(serverTcp.Connected, Is.False);
        _connectionManager.DidNotReceive().TryReserveSlot(Arg.Any<string>(), Arg.Any<bool>(), out Arg.Any<IConnectionReservation>());
    }

    [Test]
    [CancelAfter(5000)]
    public async Task Inbound_accept_loop_should_immediately_close_blocklisted_peer()
    {
        _configService.BlocklistEnabled.Returns(true);
        var blocklistService = Substitute.For<IPeerBlocklistSyncService>();
        blocklistService.IsBlocked(Arg.Any<IPAddress>()).Returns(true);

        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            blocklistService: blocklistService);

        using var cts = new CancellationTokenSource();
        await server.StartAsync(cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.ListenerSocket == null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50);
        }

        Assert.That(server.ListenerSocket, Is.Not.Null);
        var localPort = ((IPEndPoint)server.ListenerSocket.LocalEndPoint).Port;

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, localPort);

        var stream = client.GetStream();
        var buffer = new byte[16];
        var bytesRead = await stream.ReadAsync(buffer.AsMemory(), cts.Token);
        Assert.That(bytesRead, Is.EqualTo(0));

        await cts.CancelAsync();
    }

    [Test]
    public async Task Permitted_limit_of_concurrent_half_open_inbound_connections_is_enforced()
    {
        const int maxHalfOpen = 2;
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(maxHalfOpen);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("enabled");
        config.HandshakeTimeoutSeconds.Returns(30);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        using var server = new PeerServer(config, _torrentService, _connectionManager, _peerDiscovery, _multiTracker);
        var halfOpen = GetHalfOpenSemaphore(server);
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(maxHalfOpen));

        var (c1, s1) = CreateRawTcpPair();
        var (c2, s2) = CreateRawTcpPair();
        var (c3, s3) = CreateRawTcpPair();
        _clients.Add(c1);
        _clients.Add(c2);
        _clients.Add(c3);

        using var cts = new CancellationTokenSource();
        var t1 = InvokeProcessIncomingClientAsync(s1, cts.Token, server);
        var t2 = InvokeProcessIncomingClientAsync(s2, cts.Token, server);

        // Wait until both half-open slots are occupied
        for (var i = 0; i < 50 && halfOpen.CurrentCount > 0; i++)
        {
            await Task.Delay(10);
        }

        Assert.That(halfOpen.CurrentCount, Is.EqualTo(0));

        // Third inbound connection attempts to enter handshake phase while limit is reached
        using var shortCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        var t3 = InvokeProcessIncomingClientAsync(s3, shortCts.Token, server);
        await t3;

        // Since limit was reached and token timed out, s3 could not proceed
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(0));

        // Closing c1 frees a half-open slot
        c1.Close();
        await cts.CancelAsync();
        try
        {
            await t1;
        }
        catch (OperationCanceledException)
        {
        }

        try
        {
            await t2;
        }
        catch (OperationCanceledException)
        {
        }

        Assert.That(halfOpen.CurrentCount, Is.EqualTo(maxHalfOpen));
    }

    [Test]
    public void HandlePieceRequest_should_decrement_pending_request_count_when_fulfilled()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.IncomingRequestCount = 3;
        serverConn.PendingRequestCount = 4;

        var payload = BuildRequestPayload(1, 0, 16384);
        InvokeHandlePieceRequest(serverConn, payload);

        Assert.That(serverConn.IncomingRequestCount, Is.EqualTo(2));
        Assert.That(serverConn.PendingRequestCount, Is.EqualTo(4));
    }

    [Test]
    public void Processing_multiple_requests_sequentially_does_not_hit_pipeline_lockup()
    {
        var (clientConn, serverConn) = CreateTestPair();
        serverConn.MaxPipelinedRequests = 200;
        serverConn.PendingRequestCount = 0;
        serverConn.IdleChance = 0.0;

        // Send 250 requests sequentially - exceeding default limit of 200
        for (var i = 0; i < 250; i++)
        {
            var payload = BuildRequestPayload(0, i * 16, 16);
            var message = new PeerMessage { Type = PeerMessageType.Request, Payload = payload };
            InvokeHandleMessage(serverConn, message);

            var pieceMsg = clientConn.ReceiveMessage();
            Assert.That(pieceMsg, Is.Not.Null);
            Assert.That(pieceMsg.Type, Is.EqualTo(PeerMessageType.Piece));
            Assert.That(serverConn.PendingRequestCount, Is.EqualTo(0));
        }
    }

    [Test]
    public void HandleMessage_choke_resets_pending_request_count()
    {
        var conn = CreateTestConnection();
        conn.PendingRequestCount = 50;

        var message = new PeerMessage { Type = PeerMessageType.Choke };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void Disposing_connection_resets_pending_request_count()
    {
        var conn = CreateTestConnection();
        conn.PendingRequestCount = 42;

        conn.Dispose();

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_reject_request_decrements_pending_request_count()
    {
        var conn = CreateTestConnection();
        conn.PendingRequestCount = 5;

        var payload = BuildRequestPayload(1, 0, 16384);
        var message = new PeerMessage { Type = PeerMessageType.RejectRequest, Payload = payload };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(4));
    }

    [Test]
    public void HandleMessage_reject_request_releases_block_in_piece_picker_for_immediate_reassignment()
    {
        var conn = CreateTestConnection();
        conn.PeerChoking = false;
        conn.PeerPieces = new bool[5];
        conn.PeerPieces[0] = true;

        var picker = _server.PiecePicker;
        picker.AddActivePiece(0, 32768, 16384);

        var block = picker.RequestBlock(conn, 0);
        Assert.That(block, Is.Not.Null);
        Assert.That(block.IsRequested, Is.True);
        Assert.That(block.RequestedFrom, Is.EqualTo(conn));
        Assert.That(conn.PendingRequestCount, Is.EqualTo(1));

        var payload = BuildRequestPayload(block.PieceIndex, block.Begin, block.Length);
        var message = new PeerMessage { Type = PeerMessageType.RejectRequest, Payload = payload };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
        Assert.That(block.IsRequested, Is.False);
        Assert.That(block.RequestedFrom, Is.Null);

        var otherConn = CreateTestConnection();
        otherConn.PeerChoking = false;
        otherConn.PeerPieces = new bool[5];
        otherConn.PeerPieces[0] = true;

        var reassigned = picker.RequestBlock(otherConn, 0);
        Assert.That(reassigned, Is.Not.Null);
        Assert.That(reassigned.PieceIndex, Is.EqualTo(block.PieceIndex));
        Assert.That(reassigned.Begin, Is.EqualTo(block.Begin));
        Assert.That(reassigned.RequestedFrom, Is.EqualTo(otherConn));
    }

    [Test]
    public void HandleMessage_reject_request_with_fast_extension_decrements_pending_request_count_and_releases_reservation()
    {
        var conn = CreateTestConnection();
        conn.SupportsFastExtension = true;
        conn.PeerChoking = false;
        conn.PeerPieces = new bool[5];
        conn.PeerPieces[0] = true;

        var picker = _server.PiecePicker;
        picker.AddActivePiece(0, 32768, 16384);

        var block = picker.RequestBlock(conn, 0);
        Assert.That(block, Is.Not.Null);
        Assert.That(block.IsRequested, Is.True);
        Assert.That(block.RequestedFrom, Is.EqualTo(conn));
        Assert.That(conn.PendingRequestCount, Is.EqualTo(1));

        var payload = BuildRequestPayload(block.PieceIndex, block.Begin, block.Length);
        var message = new PeerMessage { Type = PeerMessageType.RejectRequest, Payload = payload };
        InvokeHandleMessage(conn, message);

        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
        Assert.That(block.IsRequested, Is.False);
        Assert.That(block.RequestedFrom, Is.Null);
    }

    [Test]
    public void HandleMessage_allowed_fast_adds_piece_index_to_remote_allowed_fast_pieces()
    {
        var conn = CreateTestConnection();
        var payload = new byte[4];
        payload[3] = 7;
        var message = new PeerMessage { Type = PeerMessageType.AllowedFast, Payload = payload };

        InvokeHandleMessage(conn, message);

        Assert.That(conn.RemoteAllowedFastPieces, Contains.Item(7));
        Assert.That(conn.SupportsFastExtension, Is.True);
    }

    [Test]
    public void CanRequestBlock_and_RequestBlock_permitted_for_remote_allowed_fast_pieces_when_peer_choking()
    {
        var conn = CreateTestConnection();
        conn.PeerChoking = true;
        conn.SupportsFastExtension = true;
        conn.RemoteAllowedFastPieces.Add(2);
        conn.PeerPieces = new bool[5];
        conn.PeerPieces[2] = true;

        var picker = _server.PiecePicker;
        picker.AddActivePiece(2, 32768, 16384);

        Assert.That(PeerServer.CanRequestBlock(conn, 2), Is.True);

        var block = _server.RequestBlock(conn, 2);
        Assert.That(block, Is.Not.Null);
        Assert.That(block.PieceIndex, Is.EqualTo(2));
        Assert.That(block.RequestedFrom, Is.EqualTo(conn));
        Assert.That(conn.PendingRequestCount, Is.EqualTo(1));
    }

    [Test]
    public void CanRequestBlock_and_RequestBlock_suppressed_for_non_allowed_fast_pieces_when_peer_choking()
    {
        var conn = CreateTestConnection();
        conn.PeerChoking = true;
        conn.SupportsFastExtension = true;
        conn.RemoteAllowedFastPieces.Add(2);
        conn.PeerPieces = new bool[5];
        conn.PeerPieces[1] = true;

        var picker = _server.PiecePicker;
        picker.AddActivePiece(1, 32768, 16384);

        Assert.That(PeerServer.CanRequestBlock(conn, 1), Is.False);

        var block = _server.RequestBlock(conn, 1);
        Assert.That(block, Is.Null);
        Assert.That(conn.PendingRequestCount, Is.EqualTo(0));
    }

    [Test]
    public void RequestBlock_prioritizes_bootstrap_remote_allowed_fast_pieces_when_starting_choked()
    {
        var conn = CreateTestConnection();
        conn.PeerChoking = true;
        conn.SupportsFastExtension = true;
        conn.RemoteAllowedFastPieces.Add(3);

        var picker = _server.PiecePicker;
        picker.AddActivePiece(1, 32768, 16384);
        picker.AddActivePiece(3, 32768, 16384);

        var block = _server.RequestBlock(conn);
        Assert.That(block, Is.Not.Null);
        Assert.That(block.PieceIndex, Is.EqualTo(3));
        Assert.That(block.RequestedFrom, Is.EqualTo(conn));
    }

    [Test]
    public void ConnectToDiscoveredPeers_should_skip_peer_endpoints_already_in_flight()
    {
        var torrent = new Torrent { Id = 1, InfoHash = "0123456789abcdef0123456789abcdef01234567", Name = "Test" };
        _connectionManager.CanAddConnectionForTorrent(torrent.InfoHash).Returns(true);

        var candidate = new DiscoveredPeer { Ip = "1.2.3.4", Port = 5000 };
        _peerDiscovery.GetPeers(torrent.InfoHash, 5).Returns(new List<DiscoveredPeer> { candidate });

        // Simulate that 1.2.3.4:5000 is already in flight
        var inFlightField = typeof(PeerServer).GetField("_inFlightOutgoingEndpoints", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var inFlightDict = (ConcurrentDictionary<string, byte>)inFlightField.GetValue(_server)!;
        inFlightDict.TryAdd("1.2.3.4:5000", 0);

        InvokeConnectToDiscoveredPeers(_server, torrent, CancellationToken.None);

        Assert.That(_server.IsOutgoingEndpointInFlight("1.2.3.4", 5000), Is.True);
    }

    [Test]
    public void HandleMessage_should_respond_with_metadata_chunk_when_metadata_is_available()
    {
        var (clientConn, serverConn) = CreateTestPair();
        const string infoHash = "0123456789abcdef0123456789abcdef01234567";
        serverConn.InfoHash = infoHash;
        serverConn.RemoteExtensions["ut_metadata"] = 2;

        var metadata = new byte[20000];
        new Random(42).NextBytes(metadata);
        _server.SetTorrentMetadata(infoHash, metadata);

        var exchange = new MetadataExchange();
        var requestBytes = exchange.BuildMetadataRequest(0);
        var payload = new byte[1 + requestBytes.Length];
        payload[0] = 2; // remote ut_metadata ID
        Array.Copy(requestBytes, 0, payload, 1, requestBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });

        var response = clientConn.ReceiveMessage();
        Assert.That(response, Is.Not.Null);
        Assert.That(response.Type, Is.EqualTo(PeerMessageType.Extended));
        Assert.That(response.Payload[0], Is.EqualTo(2));

        var parsed = exchange.ParseMetadataMessage(response.Payload[1..]);
        Assert.That(parsed.MessageType, Is.EqualTo(1));
        Assert.That(parsed.Piece, Is.EqualTo(0));
        Assert.That(parsed.TotalSize, Is.EqualTo(20000));
        Assert.That(parsed.Data, Is.Not.Null);
        Assert.That(parsed.Data.Length, Is.EqualTo(MetadataExchange.MetadataBlockSize));
    }

    [Test]
    public void HandleMessage_should_respond_with_reject_when_metadata_is_unavailable()
    {
        var (clientConn, serverConn) = CreateTestPair();
        const string infoHash = "0123456789abcdef0123456789abcdef01234567";
        serverConn.InfoHash = infoHash;
        serverConn.RemoteExtensions["ut_metadata"] = 2;

        var exchange = new MetadataExchange();
        var requestBytes = exchange.BuildMetadataRequest(0);
        var payload = new byte[1 + requestBytes.Length];
        payload[0] = 2;
        Array.Copy(requestBytes, 0, payload, 1, requestBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });

        var response = clientConn.ReceiveMessage();
        Assert.That(response, Is.Not.Null);
        Assert.That(response.Type, Is.EqualTo(PeerMessageType.Extended));
        Assert.That(response.Payload[0], Is.EqualTo(2));

        var parsed = exchange.ParseMetadataMessage(response.Payload[1..]);
        Assert.That(parsed.MessageType, Is.EqualTo(2));
        Assert.That(parsed.Piece, Is.EqualTo(0));
    }

    [Test]
    public void HandleMessage_should_respond_with_reject_when_requested_piece_is_out_of_bounds()
    {
        var (clientConn, serverConn) = CreateTestPair();
        const string infoHash = "0123456789abcdef0123456789abcdef01234567";
        serverConn.InfoHash = infoHash;
        serverConn.RemoteExtensions["ut_metadata"] = 2;

        var metadata = new byte[20000]; // 2 pieces: 0 and 1
        _server.SetTorrentMetadata(infoHash, metadata);

        var exchange = new MetadataExchange();
        var requestBytes = exchange.BuildMetadataRequest(5); // Piece 5 is out of bounds
        var payload = new byte[1 + requestBytes.Length];
        payload[0] = 2;
        Array.Copy(requestBytes, 0, payload, 1, requestBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });

        var response = clientConn.ReceiveMessage();
        Assert.That(response, Is.Not.Null);
        Assert.That(response.Type, Is.EqualTo(PeerMessageType.Extended));
        Assert.That(response.Payload[0], Is.EqualTo(2));

        var parsed = exchange.ParseMetadataMessage(response.Payload[1..]);
        Assert.That(parsed.MessageType, Is.EqualTo(2));
        Assert.That(parsed.Piece, Is.EqualTo(5));
    }

    [Test]
    public void HandleMessage_should_parse_extension_handshake_and_record_remote_extensions()
    {
        var conn = CreateTestConnection();
        var dict = new BDictionary
        {
            ["m"] = new BDictionary
            {
                ["ut_metadata"] = new BNumber(3)
            }
        };
        var handshakeBytes = dict.EncodeAsBytes();
        var payload = new byte[1 + handshakeBytes.Length];
        payload[0] = 0; // Handshake id
        Array.Copy(handshakeBytes, 0, payload, 1, handshakeBytes.Length);

        InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });

        Assert.That(conn.RemoteExtensions.ContainsKey("ut_metadata"), Is.True);
        Assert.That(conn.RemoteExtensions["ut_metadata"], Is.EqualTo(3));
    }

    [Test]
    public void HandleMessage_should_safely_ignore_unknown_extended_message_id_without_dropping_connection()
    {
        var conn = CreateTestConnection();
        var payload = new byte[] { 99, 1, 2, 3 };

        Assert.DoesNotThrow(() =>
        {
            InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });
        });

        Assert.That(conn.IsConnected, Is.True);
    }

    [Test]
    public void HandleMessage_should_safely_ignore_invalid_extended_payload_without_dropping_connection()
    {
        var conn = CreateTestConnection();

        Assert.DoesNotThrow(() =>
        {
            InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Extended, Payload = new byte[] { 1 } });
            InvokeHandleMessage(conn, new PeerMessage { Type = PeerMessageType.Extended, Payload = Array.Empty<byte>() });
        });

        Assert.That(conn.IsConnected, Is.True);
    }

    [Test]
    public void HandleMessage_should_serve_synthetic_metadata_when_physical_torrent_file_is_missing()
    {
        var (clientConn, serverConn) = CreateTestPair();
        const string infoHash = "fedcba9876543210fedcba9876543210fedcba98";
        serverConn.InfoHash = infoHash;
        serverConn.RemoteExtensions["ut_metadata"] = 2;

        var torrent = new Torrent
        {
            Id = 42,
            Name = "simulated.torrent",
            InfoHash = infoHash,
            TotalSize = 10000,
            PieceLength = 16384,
            SourcePath = "/nonexistent/path/simulated.torrent"
        };

        _torrentService.GetByInfoHash(infoHash).Returns(torrent);

        var exchange = new MetadataExchange();
        var requestBytes = exchange.BuildMetadataRequest(0);
        var payload = new byte[1 + requestBytes.Length];
        payload[0] = 2;
        Array.Copy(requestBytes, 0, payload, 1, requestBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        var response = clientConn.ReceiveMessage();
        Assert.That(response, Is.Not.Null);
        Assert.That(response.Type, Is.EqualTo(PeerMessageType.Extended));
        Assert.That(response.Payload[0], Is.EqualTo(2));

        var parsed = exchange.ParseMetadataMessage(response.Payload[1..]);
        Assert.That(parsed.MessageType, Is.EqualTo(1));
        Assert.That(parsed.Piece, Is.EqualTo(0));
        Assert.That(parsed.TotalSize, Is.GreaterThan(0));
        Assert.That(parsed.Data, Is.Not.Null);
        Assert.That(parsed.Data.Length, Is.GreaterThan(0));
    }

    [Test]
    public void ConnectToPeer_should_reject_self_connection_when_port_matches_listening_port_on_loopback()
    {
        _configService.ListeningPort.Returns(6881);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = 6881,
            Source = "pex"
        };

        InvokeConnectToPeer(_server, torrent, candidate);

        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);
    }

    [Test]
    public void HandleExtendedMessage_should_filter_seeders_when_torrent_is_seeding()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "SeedingTorrent",
            Progress = 1.0
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteExtensions["ut_pex"] = 1;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x02 }, // Seeder
            new PeerInfo { Ip = "93.184.216.35", Port = 6882, Flags = 0x00 }  // Leecher
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1; // ut_pex extension ID
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.Received(1).AddPeers(
            torrent.InfoHash,
            Arg.Is<IEnumerable<PeerInfo>>(p => p.Count() == 1 && p.First().Ip == "93.184.216.35" && !p.First().IsSeeder),
            "pex");
    }

    [Test]
    public void HandleExtendedMessage_should_retain_and_prioritize_seeders_when_torrent_is_downloading()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 2,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "DownloadingTorrent",
            Progress = 0.4
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteExtensions["ut_pex"] = 1;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.35", Port = 6882, Flags = 0x00 }, // Leecher first
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x02 }  // Seeder second
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1; // ut_pex extension ID
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.Received(1).AddPeers(
            torrent.InfoHash,
            Arg.Is<IEnumerable<PeerInfo>>(p => p.Count() == 2 &&
                p.First().Ip == "93.184.216.34" && p.First().IsSeeder &&
                p.Last().Ip == "93.184.216.35" && !p.Last().IsSeeder),
            "pex");
    }

    [Test]
    public void HandleExtendedMessage_pex_received_under_55_seconds_apart_should_be_dropped_as_rate_limit_violation()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "RateLimitTorrent",
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteExtensions["ut_pex"] = 1;
        serverConn.LastPexReceived = DateTime.UtcNow.AddSeconds(-30);

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1;
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.DidNotReceive().AddPeers(Arg.Any<string>(), Arg.Any<IEnumerable<PeerInfo>>(), Arg.Any<string>());
        Assert.That(serverConn.PexRateLimitViolations, Is.EqualTo(1));
    }

    [Test]
    public void HandleExtendedMessage_repeated_pex_rate_limit_violations_should_trigger_peer_disconnection()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "FloodTorrent",
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteExtensions["ut_pex"] = 1;
        serverConn.LastPexReceived = DateTime.UtcNow.AddSeconds(-10);
        serverConn.PexRateLimitViolations = 3;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1;
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        Assert.That(serverConn.PexRateLimitViolations, Is.EqualTo(4));
        _connectionManager.Received(1).Remove(serverConn);
        _peerDiscovery.DidNotReceive().AddPeers(Arg.Any<string>(), Arg.Any<IEnumerable<PeerInfo>>(), Arg.Any<string>());
    }

    [Test]
    public void HandleExtendedMessage_valid_pex_spaced_at_least_55_seconds_apart_should_reset_violations_and_process_normally()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ValidTorrent",
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteExtensions["ut_pex"] = 1;
        serverConn.LastPexReceived = DateTime.UtcNow.AddSeconds(-60);
        serverConn.PexRateLimitViolations = 2;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1;
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        Assert.That(serverConn.PexRateLimitViolations, Is.EqualTo(0));
        Assert.That(serverConn.LastPexReceived, Is.GreaterThan(DateTime.UtcNow.AddSeconds(-5)));
        _peerDiscovery.Received(1).AddPeers(torrent.InfoHash, Arg.Any<IEnumerable<PeerInfo>>(), "pex");
    }

    [Test]
    public void HandleExtendedMessage_handshake_should_extract_and_store_ut_pex_id_on_connection()
    {
        var (_, serverConn) = CreateTestPair();
        var dict = new BDictionary
        {
            ["m"] = new BDictionary
            {
                ["ut_pex"] = new BNumber(5),
                ["ut_metadata"] = new BNumber(2)
            }
        };

        var handshakeBytes = dict.EncodeAsBytes();
        var payload = new byte[1 + handshakeBytes.Length];
        payload[0] = 0; // Extension handshake ID
        Array.Copy(handshakeBytes, 0, payload, 1, handshakeBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload });

        Assert.That(serverConn.RemoteUtPexId, Is.EqualTo(5));
        Assert.That(serverConn.SupportsPex, Is.True);
        Assert.That(serverConn.RemoteExtensions.ContainsKey("ut_pex"), Is.True);
        Assert.That(serverConn.RemoteExtensions["ut_pex"], Is.EqualTo(5));
    }

    [Test]
    public void HandleExtendedMessage_incoming_pex_matching_remote_ut_pex_id_should_parse_and_add_peers()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 3,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "PexMatchingTest",
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteUtPexId = 7;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 7; // Matches RemoteUtPexId
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.Received(1).AddPeers(torrent.InfoHash, Arg.Any<IEnumerable<PeerInfo>>(), "pex");
    }

    [Test]
    public void HandleExtendedMessage_pex_when_disabled_in_config_should_not_add_peers()
    {
        _configService.EnablePex.Returns(false);

        var torrent = new Torrent
        {
            Id = 4,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "DisabledPexTest",
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteUtPexId = 1;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1;
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.DidNotReceive().AddPeers(Arg.Any<string>(), Arg.Any<IEnumerable<PeerInfo>>(), Arg.Any<string>());
    }

    [Test]
    public void HandleExtendedMessage_pex_when_torrent_is_private_should_not_add_peers()
    {
        _configService.EnablePex.Returns(true);

        var torrent = new Torrent
        {
            Id = 5,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "PrivatePexTest",
            IsPrivate = true,
            Progress = 0.5
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var (_, serverConn) = CreateTestPair();
        serverConn.InfoHash = torrent.InfoHash;
        serverConn.RemoteUtPexId = 1;

        var peerExchange = new PeerExchange(_configService);
        var added = new List<PeerInfo>
        {
            new PeerInfo { Ip = "93.184.216.34", Port = 6881, Flags = 0x00 }
        };

        var pexBytes = peerExchange.BuildPexMessage(added, new List<PeerInfo>());
        var payload = new byte[1 + pexBytes.Length];
        payload[0] = 1;
        Array.Copy(pexBytes, 0, payload, 1, pexBytes.Length);

        InvokeHandleMessage(serverConn, new PeerMessage { Type = PeerMessageType.Extended, Payload = payload }, torrent);

        _peerDiscovery.DidNotReceive().AddPeers(Arg.Any<string>(), Arg.Any<IEnumerable<PeerInfo>>(), Arg.Any<string>());
    }

    [Test]
    public void BuildPexMessage_should_build_pex_payload_for_active_connections()
    {
        _configService.EnablePex.Returns(true);
        _configService.PexMaxPeersPerMessage.Returns(50);

        var torrent = new Torrent
        {
            Id = 6,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "BuildPexTorrent",
            IsPrivate = false
        };

        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var ms1 = new MemoryStream();
        var conn1 = new PeerConnection(ms1, "93.184.216.34", 6881) { InfoHash = torrent.InfoHash };
        var ms2 = new MemoryStream();
        var conn2 = new PeerConnection(ms2, "93.184.216.35", 6882) { InfoHash = torrent.InfoHash };

        _connectionManager.GetConnections(torrent.InfoHash).Returns(new List<PeerConnection> { conn1, conn2 });

        var pexBytes = _server.BuildPexMessage(torrent.InfoHash);
        Assert.That(pexBytes, Is.Not.Null);
        Assert.That(pexBytes.Length, Is.GreaterThan(0));

        var peerExchange = new PeerExchange(_configService);
        var parsed = peerExchange.ParsePexMessage(pexBytes);
        Assert.That(parsed.Added, Has.Count.EqualTo(2));
    }

    [Test]
    public void BroadcastPex_should_dispatch_pex_messages_to_connected_peers_supporting_pex()
    {
        _configService.EnablePex.Returns(true);
        _configService.ExtensionUtPex.Returns(true);
        _configService.PexMaxPeersPerMessage.Returns(50);

        var torrent = new Torrent
        {
            Id = 7,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "BroadcastPexTorrent",
            IsPrivate = false
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });
        _torrentService.GetByInfoHash(torrent.InfoHash).Returns(torrent);

        var ms1 = new MemoryStream();
        var conn1 = new PeerConnection(ms1, "93.184.216.34", 6881)
        {
            InfoHash = torrent.InfoHash,
            RemoteUtPexId = 1
        };

        var ms2 = new MemoryStream();
        var conn2 = new PeerConnection(ms2, "93.184.216.35", 6882)
        {
            InfoHash = torrent.InfoHash,
            RemoteUtPexId = 1
        };

        var connections = new List<PeerConnection> { conn1, conn2 };
        _connectionManager.GetAllConnections().Returns(connections);
        _connectionManager.GetConnections(torrent.InfoHash).Returns(connections);

        _server.BroadcastPex(torrent.InfoHash);

        Assert.That(conn1.PexTracker.LastPexSent, Is.GreaterThan(DateTime.MinValue));
        Assert.That(conn2.PexTracker.LastPexSent, Is.GreaterThan(DateTime.MinValue));
    }

    [Test]
    public void BroadcastPex_should_not_dispatch_when_pex_is_disabled()
    {
        _configService.EnablePex.Returns(false);

        var torrent = new Torrent
        {
            Id = 8,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "DisabledBroadcastTorrent"
        };

        _torrentService.GetAll().Returns(new List<Torrent> { torrent });

        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "93.184.216.34", 6881)
        {
            InfoHash = torrent.InfoHash,
            RemoteUtPexId = 1
        };

        _connectionManager.GetAllConnections().Returns(new List<PeerConnection> { conn });

        _server.BroadcastPex(torrent.InfoHash);

        Assert.That(conn.PexTracker.LastPexSent, Is.EqualTo(DateTime.MinValue));
    }

    [Test]
    public void SendInitialAvailability_should_send_have_all_to_fast_peer_when_torrent_is_complete()
    {
        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            SupportsFastExtension = true
        };

        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Progress = 1.0,
            PieceCount = 10,
            Status = TorrentStatus.Seeding
        };

        _server.SendInitialAvailability(conn, torrent);

        var data = ms.ToArray();
        Assert.That(data.Length, Is.GreaterThanOrEqualTo(5));
        Assert.That(data[4], Is.EqualTo((byte)PeerMessageType.HaveAll));
    }

    [Test]
    public void SendInitialAvailability_should_send_have_none_to_fast_peer_when_torrent_is_empty()
    {
        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            SupportsFastExtension = true
        };

        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Progress = 0.0,
            Downloaded = 0,
            PieceCount = 10,
            Status = TorrentStatus.Downloading
        };

        _server.SendInitialAvailability(conn, torrent);

        var data = ms.ToArray();
        Assert.That(data.Length, Is.GreaterThanOrEqualTo(5));
        Assert.That(data[4], Is.EqualTo((byte)PeerMessageType.HaveNone));
    }

    [Test]
    public void SendInitialAvailability_should_send_dynamic_bitfield_with_only_verified_pieces_set_when_torrent_is_partial()
    {
        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            SupportsFastExtension = true
        };

        var pieceStorage = Substitute.For<IPieceStorage>();
        var verified = new bool[16];
        verified[0] = true;
        verified[2] = true;
        verified[8] = true;

        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Progress = 0.3,
            Downloaded = 1000,
            PieceCount = 16,
            Status = TorrentStatus.Downloading
        };

        pieceStorage.GetVerifiedPieces(torrent.InfoHash).Returns(verified);

        var serverWithStorage = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            pieceStorage: pieceStorage);

        serverWithStorage.SendInitialAvailability(conn, torrent);

        var data = ms.ToArray();
        Assert.That(data.Length, Is.GreaterThanOrEqualTo(5));
        Assert.That(data[4], Is.EqualTo((byte)PeerMessageType.Bitfield));

        var bitfield = data[5..];
        Assert.That(bitfield.Length, Is.EqualTo(2));

        // Byte 0: piece 0 (0x80) | piece 2 (0x20) = 0xA0
        Assert.That(bitfield[0], Is.EqualTo(0xA0));
        // Byte 1: piece 8 (0x80) = 0x80
        Assert.That(bitfield[1], Is.EqualTo(0x80));
    }

    [Test]
    public void SendInitialAvailability_should_send_full_bitfield_to_non_fast_peer_when_torrent_is_complete()
    {
        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            SupportsFastExtension = false
        };

        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Progress = 1.0,
            PieceCount = 10,
            Status = TorrentStatus.Seeding
        };

        _server.SendInitialAvailability(conn, torrent);

        var data = ms.ToArray();
        Assert.That(data.Length, Is.GreaterThanOrEqualTo(5));
        Assert.That(data[4], Is.EqualTo((byte)PeerMessageType.Bitfield));

        var bitfield = data[5..];
        Assert.That(bitfield.Length, Is.EqualTo(2));
        Assert.That(bitfield[0], Is.EqualTo(0xFF));
        Assert.That(bitfield[1], Is.EqualTo(0xC0));
    }

    [Test]
    public void SendInitialAvailability_should_send_zero_bitfield_to_non_fast_peer_when_torrent_is_empty()
    {
        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            SupportsFastExtension = false
        };

        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Progress = 0.0,
            Downloaded = 0,
            PieceCount = 10,
            Status = TorrentStatus.Downloading
        };

        _server.SendInitialAvailability(conn, torrent);

        var data = ms.ToArray();
        Assert.That(data.Length, Is.GreaterThanOrEqualTo(5));
        Assert.That(data[4], Is.EqualTo((byte)PeerMessageType.Bitfield));

        var bitfield = data[5..];
        Assert.That(bitfield.Length, Is.EqualTo(2));
        Assert.That(bitfield[0], Is.EqualTo(0x00));
        Assert.That(bitfield[1], Is.EqualTo(0x00));
    }

    [Test]
    [CancelAfter(5000)]
    public async Task ProcessCandidateAsync_should_close_and_dispose_when_remote_peer_returns_different_info_hash()
    {
        _configService.EncryptionMode.Returns("disabled");
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string expectedHash = "0102030405060708091011121314151617181920";
        const string differentHash = "9999999999999999999999999999999999999999";

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = expectedHash,
            Name = "ExpectedTorrent",
            PieceCount = 10,
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker",
        };

        using var cts = new CancellationTokenSource();

        var serverTask = Task.Run(async () =>
        {
            using var remotePeer = await listener.AcceptTcpClientAsync(cts.Token);
            var stream = remotePeer.GetStream();

            var recvBuf = new byte[68];
            var readTotal = 0;
            while (readTotal < 68)
            {
                var r = await stream.ReadAsync(recvBuf.AsMemory(readTotal, 68 - readTotal), cts.Token);
                if (r == 0)
                {
                    break;
                }

                readTotal += r;
            }

            var replyHandshake = BuildBtHandshake(differentHash, "-SD0001-999999999999");
            await stream.WriteAsync(replyHandshake, cts.Token);
            await stream.FlushAsync(cts.Token);

            var readAfterMismatch = await stream.ReadAsync(new byte[10], cts.Token);
            Assert.That(readAfterMismatch, Is.EqualTo(0));
        });

        await InvokeConnectToPeerAsync(torrent, candidate, cts.Token);
        await serverTask;

        _peerDiscovery.Received(1).MarkAttempted(expectedHash, candidate.Ip, candidate.Port, false);
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _connectionManager.DidNotReceive().TryAdd(Arg.Any<PeerConnection>(), Arg.Any<IConnectionReservation>());
    }

    [Test]
    [CancelAfter(5000)]
    public void HandleConnection_should_drop_incoming_connection_immediately_when_info_hash_is_unknown()
    {
        var (clientTcp, serverTcp) = CreateRawTcpPair();
        _clients.Add(clientTcp);

        var handshake = BuildBtHandshake(
            "0102030405060708091011121314151617181920",
            "-SD0001-012345678901");
        var stream = clientTcp.GetStream();
        stream.Write(handshake, 0, handshake.Length);
        stream.Flush();

        _torrentService.GetAll().Returns(new List<Torrent>());

        using var cts = new CancellationTokenSource();
        InvokeHandleConnection(serverTcp, cts.Token);

        var buf = new byte[10];
        var bytesRead = 0;
        try
        {
            bytesRead = stream.Read(buf, 0, buf.Length);
        }
        catch (IOException)
        {
            bytesRead = 0;
        }

        Assert.That(bytesRead, Is.EqualTo(0));
        _connectionManager.DidNotReceive().TryAdd(Arg.Any<PeerConnection>(), Arg.Any<IConnectionReservation>());
    }

    private Task InvokeConnectToPeerAsync(Torrent torrent, DiscoveredPeer candidate, CancellationToken ct, PeerServer server = null)
    {
        var target = server ?? _server;
        var method = typeof(PeerServer).GetMethod(
            "ConnectToPeerAsync",
            BindingFlags.NonPublic | BindingFlags.Instance,
            null,
            new[] { typeof(Torrent), typeof(DiscoveredPeer), typeof(CancellationToken), typeof(IConnectionReservation) },
            null)!;
        return (Task)method.Invoke(target, new object[] { torrent, candidate, ct, null })!;
    }

    [Test]
    public void HandleMessage_Have_should_send_interested_when_remote_peer_has_missing_piece()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        var havePayload = new byte[] { 0, 0, 0, 1 };
        var haveMsg = new PeerMessage { Type = PeerMessageType.Have, Payload = havePayload };

        InvokeHandleMessage(serverConn, haveMsg, torrent);

        Assert.That(serverConn.AmInterested, Is.True);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.Interested));
    }

    [Test]
    public void HandleMessage_Have_should_send_not_interested_when_local_already_has_piece()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 1.0,
            Status = TorrentStatus.Seeding
        };

        serverConn.AmInterested = true;
        var havePayload = new byte[] { 0, 0, 0, 1 };
        var haveMsg = new PeerMessage { Type = PeerMessageType.Have, Payload = havePayload };

        InvokeHandleMessage(serverConn, haveMsg, torrent);

        Assert.That(serverConn.AmInterested, Is.False);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.NotInterested));
    }

    [Test]
    public void HandleMessage_Have_should_update_SwarmPieceHistogram()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "1111222233334444555566667777888899990000",
            Name = "HistogramTest",
            PieceCount = 4,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        var havePayload = new byte[] { 0, 0, 0, 2 };
        var haveMsg = new PeerMessage { Type = PeerMessageType.Have, Payload = havePayload };

        InvokeHandleMessage(serverConn, haveMsg, torrent);

        var histogram = _server.GetSwarmPieceHistogram(torrent.InfoHash);
        Assert.That(histogram, Is.Not.Null);
        Assert.That(histogram.GetAvailability(2), Is.EqualTo(1));
        Assert.That(histogram.GetAvailability(0), Is.EqualTo(0));
        Assert.That(serverConn.HaveCount, Is.EqualTo(1));
    }

    [Test]
    public void HandleMessage_Bitfield_should_update_SwarmPieceHistogram()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "2222333344445555666677778888999900001111",
            Name = "HistogramBitfieldTest",
            PieceCount = 8,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        var bitfieldPayload = new byte[] { 0b10100000 };
        var bitfieldMsg = new PeerMessage { Type = PeerMessageType.Bitfield, Payload = bitfieldPayload };

        InvokeHandleMessage(serverConn, bitfieldMsg, torrent);

        var histogram = _server.GetSwarmPieceHistogram(torrent.InfoHash);
        Assert.That(histogram, Is.Not.Null);
        Assert.That(histogram.GetAvailability(0), Is.EqualTo(1));
        Assert.That(histogram.GetAvailability(1), Is.EqualTo(0));
        Assert.That(histogram.GetAvailability(2), Is.EqualTo(1));
        Assert.That(histogram.GetAvailability(3), Is.EqualTo(0));
        Assert.That(serverConn.HaveCount, Is.EqualTo(2));
    }

    [Test]
    public void HandleMessage_Bitfield_should_send_interested_when_remote_peer_has_missing_pieces()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 8,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        var bitfieldPayload = new byte[] { 0b10000000 };
        var bitfieldMsg = new PeerMessage { Type = PeerMessageType.Bitfield, Payload = bitfieldPayload };

        InvokeHandleMessage(serverConn, bitfieldMsg, torrent);

        Assert.That(serverConn.AmInterested, Is.True);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.Interested));
    }

    [Test]
    public void HandleMessage_HaveAll_should_send_interested_when_local_has_missing_pieces()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        var haveAllMsg = new PeerMessage { Type = PeerMessageType.HaveAll };

        InvokeHandleMessage(serverConn, haveAllMsg, torrent);

        Assert.That(serverConn.AmInterested, Is.True);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.Interested));
    }

    [Test]
    public void HandleMessage_HaveNone_should_send_not_interested_when_previously_interested()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 0.0,
            Status = TorrentStatus.Downloading
        };

        serverConn.AmInterested = true;
        var haveNoneMsg = new PeerMessage { Type = PeerMessageType.HaveNone };

        InvokeHandleMessage(serverConn, haveNoneMsg, torrent);

        Assert.That(serverConn.AmInterested, Is.False);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.NotInterested));
    }

    [Test]
    public void OnTorrentCompleted_should_send_not_interested_to_all_interested_connections()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 1.0,
            Status = TorrentStatus.Seeding
        };

        serverConn.AmInterested = true;
        _connectionManager.GetConnections(torrent.InfoHash).Returns(new List<PeerConnection> { serverConn });

        _server.OnTorrentCompleted(torrent);

        Assert.That(serverConn.AmInterested, Is.False);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.NotInterested));
    }

    [Test]
    public void TorrentDownloadCompletedEvent_should_send_not_interested_to_interested_connections()
    {
        var (clientConn, serverConn) = CreateTestPair();
        var torrent = new Torrent
        {
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "TestTorrent",
            PieceCount = 4,
            Progress = 1.0,
            Status = TorrentStatus.Seeding
        };

        serverConn.AmInterested = true;
        _connectionManager.GetConnections(torrent.InfoHash).Returns(new List<PeerConnection> { serverConn });

        _server.Handle(new TorrentDownloadCompletedEvent(torrent));

        Assert.That(serverConn.AmInterested, Is.False);
        clientConn.MessageReadTimeoutMs = 1000;
        var msg = clientConn.ReceiveMessage();
        Assert.That(msg, Is.Not.Null);
        Assert.That(msg.Type, Is.EqualTo(PeerMessageType.NotInterested));
    }

    [Test]
    public void PeerServer_constructor_should_subscribe_to_UtpManager_OnConnectionAccepted()
    {
        var utpManager = Substitute.For<IUtpManager>();
        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager);

        var mockConn = Substitute.For<IUtpConnection>();
        mockConn.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 55123));
        mockConn.IsConnected.Returns(true);
        var ms = new MemoryStream();
        mockConn.GetStream().Returns(ms);

        Assert.DoesNotThrow(() =>
        {
            utpManager.OnConnectionAccepted += Raise.Event<Action<IUtpConnection>>(mockConn);
        });
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_process_connection_and_call_stream()
    {
        var utpManager = Substitute.For<IUtpManager>();
        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager);

        var mockConn = Substitute.For<IUtpConnection>();
        var ep = new IPEndPoint(IPAddress.Parse("127.0.0.1"), 55124);
        mockConn.RemoteEndPoint.Returns(ep);
        mockConn.IsConnected.Returns(true);
        var ms = new MemoryStream();
        mockConn.GetStream().Returns(ms);

        await server.ProcessIncomingUtpConnectionAsync(mockConn);

        mockConn.Received().GetStream();
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_reject_when_vpn_fail_closed_active()
    {
        var vpnKillSwitch = Substitute.For<IVpnKillSwitchService>();
        vpnKillSwitch.IsFailClosedActive.Returns(true);

        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            vpnKillSwitchService: vpnKillSwitch);

        var mockConn = Substitute.For<IUtpConnection>();
        mockConn.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 55125));
        mockConn.IsConnected.Returns(true);

        await server.ProcessIncomingUtpConnectionAsync(mockConn);

        mockConn.Received().Dispose();
        mockConn.DidNotReceive().GetStream();
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_reject_when_max_connections_per_ip_exceeded()
    {
        _configService.MaxConnectionsPerIp.Returns(1);

        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker);

        var mockConn1 = Substitute.For<IUtpConnection>();
        mockConn1.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Parse("192.168.2.50"), 55126));
        mockConn1.IsConnected.Returns(true);
        mockConn1.GetStream().Returns(new MemoryStream());

        var mockConn2 = Substitute.For<IUtpConnection>();
        mockConn2.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Parse("192.168.2.50"), 55127));
        mockConn2.IsConnected.Returns(true);

        // Pre-fill IP count to max
        var ipDictField = typeof(PeerServer).GetField("_connectionsPerIp", BindingFlags.NonPublic | BindingFlags.Instance);
        var ipDict = (ConcurrentDictionary<string, int>)ipDictField.GetValue(server);
        ipDict["192.168.2.50"] = 1;

        await server.ProcessIncomingUtpConnectionAsync(mockConn2);

        mockConn2.Received().Dispose();
        mockConn2.DidNotReceive().GetStream();
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_handle_stream_error_gracefully()
    {
        using var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker);

        var mockConn = Substitute.For<IUtpConnection>();
        mockConn.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 55128));
        mockConn.IsConnected.Returns(true);
        mockConn.GetStream().Returns(_ => throw new IOException("Simulated uTP stream read failure"));

        await Assert.DoesNotThrowAsync(async () => await server.ProcessIncomingUtpConnectionAsync(mockConn));
        mockConn.Received().Dispose();
    }

    [Test]
    [CancelAfter(5000)]
    public async Task Outbound_connection_releases_half_open_semaphore_immediately_after_handshake_before_session_completion()
    {
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(50);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("disabled");
        config.HandshakeTimeoutSeconds.Returns(5);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        using var server = new PeerServer(
            config,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            mseSkeyRegistry: _mseSkeyRegistry);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var halfOpen = GetHalfOpenSemaphore(server);
        var initialCount = halfOpen.CurrentCount;

        const string infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker"
        };

        using var cts = new CancellationTokenSource();
        TcpClient remotePeer = null;

        var serverTask = Task.Run(async () =>
        {
            remotePeer = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(remotePeer);
            var stream = remotePeer.GetStream();

            var recvBuf = new byte[68];
            var readTotal = 0;
            while (readTotal < 68)
            {
                var r = await stream.ReadAsync(recvBuf.AsMemory(readTotal, 68 - readTotal), cts.Token);
                if (r == 0)
                {
                    break;
                }

                readTotal += r;
            }

            var replyHandshake = BuildBtHandshake(infoHash, "-SD0001-999999999999");
            await stream.WriteAsync(replyHandshake, cts.Token);
            await stream.FlushAsync(cts.Token);
        });

        var connectTask = InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);

        await serverTask;

        // Wait for handshake to succeed and connection to be established
        for (var i = 0; i < 100 && halfOpen.CurrentCount < initialCount; i++)
        {
            await Task.Delay(20);
        }

        // The half-open permit must be released immediately upon handshake completion
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(initialCount));

        // However, the peer session must still be active (not completed) because the peer is still connected
        Assert.That(connectTask.IsCompleted, Is.False);

        // Terminate the connection to allow session cleanup
        remotePeer?.Close();
        await cts.CancelAsync();
        try
        {
            await connectTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    [CancelAfter(5000)]
    public async Task Outbound_connection_releases_half_open_semaphore_when_connection_attempt_fails()
    {
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(50);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("disabled");
        config.HandshakeTimeoutSeconds.Returns(5);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        using var server = new PeerServer(
            config,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            mseSkeyRegistry: _mseSkeyRegistry);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var halfOpen = GetHalfOpenSemaphore(server);
        var initialCount = halfOpen.CurrentCount;

        const string infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker"
        };

        using var cts = new CancellationTokenSource();

        var serverTask = Task.Run(async () =>
        {
            using var remotePeer = await listener.AcceptTcpClientAsync(cts.Token);
            // Immediately close the connection so the handshake fails
            remotePeer.Close();
        });

        await InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);
        await serverTask;

        // The half-open permit must be released even when the connection fails
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(initialCount));
    }

    [Test]
    [CancelAfter(10000)]
    public async Task Multiple_subsequent_outbound_connections_are_not_starved_by_established_active_sessions()
    {
        const int maxHalfOpen = 1;
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(maxHalfOpen);
        config.MaxConnectionsPerIp.Returns(10);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("disabled");
        config.HandshakeTimeoutSeconds.Returns(5);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        var connectionManager = Substitute.For<IConnectionManager>();
        connectionManager.TryReserveSlot(Arg.Any<string>(), Arg.Any<bool>(), out Arg.Any<IConnectionReservation>())
            .Returns(x =>
            {
                x[2] = Substitute.For<IConnectionReservation>();
                return true;
            });
        connectionManager.TryAdd(Arg.Any<PeerConnection>(), Arg.Any<IConnectionReservation>())
            .Returns(true);

        using var server = new PeerServer(
            config,
            _torrentService,
            connectionManager,
            _peerDiscovery,
            _multiTracker,
            mseSkeyRegistry: _mseSkeyRegistry);

        var halfOpen = GetHalfOpenSemaphore(server);
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(1));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker"
        };

        using var cts = new CancellationTokenSource();
        TcpClient client1 = null;
        TcpClient client2 = null;

        var serverTask = Task.Run(async () =>
        {
            client1 = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(client1);
            var stream1 = client1.GetStream();
            var buf1 = new byte[68];
            var readTotal1 = 0;
            while (readTotal1 < 68)
            {
                var r = await stream1.ReadAsync(buf1.AsMemory(readTotal1, 68 - readTotal1), cts.Token);
                if (r == 0)
                {
                    break;
                }

                readTotal1 += r;
            }

            var reply1 = BuildBtHandshake(infoHash, "-SD0001-111111111111");
            await stream1.WriteAsync(reply1, cts.Token);
            await stream1.FlushAsync(cts.Token);

            client2 = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(client2);
            var stream2 = client2.GetStream();
            var buf2 = new byte[68];
            var readTotal2 = 0;
            while (readTotal2 < 68)
            {
                var r = await stream2.ReadAsync(buf2.AsMemory(readTotal2, 68 - readTotal2), cts.Token);
                if (r == 0)
                {
                    break;
                }

                readTotal2 += r;
            }

            var reply2 = BuildBtHandshake(infoHash, "-SD0001-222222222222");
            await stream2.WriteAsync(reply2, cts.Token);
            await stream2.FlushAsync(cts.Token);
        });

        // Start first outbound connection
        var connectTask1 = InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);

        // Wait for first handshake to complete and its half-open permit to be released
        for (var i = 0; i < 120 && halfOpen.CurrentCount < 1; i++)
        {
            await Task.Delay(25);
        }

        // Connection 1 is still actively running its session loop
        Assert.That(connectTask1.IsCompleted, Is.False);
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(1));

        // Start second outbound connection - with MaximumHalfOpenConnections=1, this would starve and fail
        // if connection 1 had held the permit for its session duration
        var connectTask2 = InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);

        // Wait for second handshake to complete and release its permit
        for (var i = 0; i < 120 && halfOpen.CurrentCount < 1; i++)
        {
            await Task.Delay(25);
        }

        await serverTask;

        // The accept loop returns once both replies are written. The client releases
        // its half-open permit only after it finishes reading that reply, so the
        // count can still be zero for a moment after serverTask completes.
        for (var i = 0; i < 120 && halfOpen.CurrentCount < 1; i++)
        {
            await Task.Delay(25);
        }

        // Both connections established successfully despite MaximumHalfOpenConnections = 1
        Assert.That(halfOpen.CurrentCount, Is.EqualTo(1));
        Assert.That(connectTask1.IsCompleted, Is.False);
        Assert.That(connectTask2.IsCompleted, Is.False);

        // Clean up connections
        client1?.Close();
        client2?.Close();
        await cts.CancelAsync();
        try
        {
            await Task.WhenAll(connectTask1, connectTask2);
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    [CancelAfter(10000)]
    public async Task Outbound_connection_in_prefer_encrypted_mode_falls_back_to_plaintext_when_mse_rejected()
    {
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(50);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("prefer");
        config.HandshakeTimeoutSeconds.Returns(5);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        using var server = new PeerServer(
            config,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            mseSkeyRegistry: _mseSkeyRegistry);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker"
        };

        using var cts = new CancellationTokenSource();
        TcpClient remotePeer1 = null;
        TcpClient remotePeer2 = null;

        var serverTask = Task.Run(async () =>
        {
            // 1st connection: MSE attempt from PeerServer. Remote peer closes immediately to simulate non-MSE peer.
            remotePeer1 = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(remotePeer1);
            remotePeer1.Close();

            // 2nd connection: Plaintext fallback from PeerServer.
            remotePeer2 = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(remotePeer2);
            var stream = remotePeer2.GetStream();

            var recvBuf = new byte[68];
            var readTotal = 0;
            while (readTotal < 68)
            {
                var r = await stream.ReadAsync(recvBuf.AsMemory(readTotal, 68 - readTotal), cts.Token);
                if (r == 0) break;
                readTotal += r;
            }

            Assert.That(readTotal, Is.EqualTo(68));
            Assert.That(recvBuf[0], Is.EqualTo(0x13)); // Standard BT handshake

            var replyHandshake = BuildBtHandshake(infoHash, "-SD0001-999999999999");
            await stream.WriteAsync(replyHandshake, cts.Token);
            await stream.FlushAsync(cts.Token);
        });

        var connectTask = InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);

        await serverTask;

        // Wait for the plaintext fallback Add. Earlier calls such as IsPeerBanned must not count.
        var addedPlaintext = false;
        for (var i = 0; i < 100; i++)
        {
            addedPlaintext = _connectionManager.ReceivedCalls().Any(call =>
                call.GetMethodInfo().Name == nameof(IConnectionManager.Add) &&
                call.GetArguments().FirstOrDefault() is PeerConnection added &&
                !added.IsEncrypted &&
                added.EncryptionMethod == CryptoMethod.PlainText);
            if (addedPlaintext)
            {
                break;
            }

            await Task.Delay(20);
        }

        Assert.That(addedPlaintext, Is.True, "plaintext fallback connection was not added");
        _connectionManager.Received(1).Add(Arg.Is<PeerConnection>(c => !c.IsEncrypted && c.EncryptionMethod == CryptoMethod.PlainText));
        _peerDiscovery.Received(1).MarkAttempted(infoHash, candidate.Ip, candidate.Port, true);

        remotePeer2?.Close();
        await cts.CancelAsync();
        try
        {
            await connectTask;
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Test]
    [CancelAfter(5000)]
    public async Task Outbound_connection_in_require_encrypted_mode_aborts_when_mse_rejected()
    {
        var config = Substitute.For<IConfigService>();
        config.MaxGlobalConnections.Returns(200);
        config.MaximumHalfOpenConnections.Returns(50);
        config.ListeningPort.Returns(0);
        config.EncryptionMode.Returns("required");
        config.HandshakeTimeoutSeconds.Returns(5);
        config.MessageReadTimeoutSeconds.Returns(60);
        config.KeepAliveIntervalSeconds.Returns(120);
        config.PeerRequestCount.Returns(200);
        config.PeerIdleChance.Returns(0.0);
        config.PeerContactIntervalSeconds.Returns(300);

        using var server = new PeerServer(
            config,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            mseSkeyRegistry: _mseSkeyRegistry);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        const string infoHash = "0102030405060708091011121314151617181920";
        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = infoHash,
            Name = "TestTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "Tracker"
        };

        using var cts = new CancellationTokenSource();
        TcpClient remotePeer = null;

        var serverTask = Task.Run(async () =>
        {
            remotePeer = await listener.AcceptTcpClientAsync(cts.Token);
            _clients.Add(remotePeer);
            remotePeer.Close();
        });

        await InvokeConnectToPeerAsync(torrent, candidate, cts.Token, server);
        await serverTask;

        _peerDiscovery.Received(1).MarkAttempted(infoHash, candidate.Ip, candidate.Port, false);
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
    }

    [Test]
    public void HandleMessage_Piece_should_buffer_block_and_verify_valid_sha1_hash()
    {
        var pieceCache = new PieceCache();
        _server.PieceCache = pieceCache;

        var pieceData = new byte[16384];
        new Random(42).NextBytes(pieceData);
        var expectedHash = SHA1.HashData(pieceData);

        var torrent = new Torrent
        {
            Id = 1,
            Name = "test-torrent",
            InfoHash = "1111222233334444555566667777888899990000",
            PieceCount = 1,
            PieceLength = 16384,
            TotalSize = 16384,
            PieceHashes = expectedHash,
            Status = TorrentStatus.Downloading
        };

        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            MatchedTorrent = torrent
        };
        _connections.Add(conn);

        var payload = new byte[8 + pieceData.Length];
        Buffer.BlockCopy(pieceData, 0, payload, 8, pieceData.Length);

        var message = new PeerMessage
        {
            Type = PeerMessageType.Piece,
            Payload = payload
        };

        InvokeHandleMessage(conn, message, torrent);

        Assert.That(conn.CorruptionCount, Is.EqualTo(0));
        Assert.That(pieceCache.IsPieceFlushed(torrent.Id, 0), Is.True);
    }

    [Test]
    public void HandleMessage_Piece_corrupted_piece_data_fails_verification_and_increments_corruption_count()
    {
        var pieceCache = new PieceCache();
        _server.PieceCache = pieceCache;

        var pieceData = new byte[16384];
        new Random(42).NextBytes(pieceData);
        var expectedHash = SHA1.HashData(pieceData);

        var torrent = new Torrent
        {
            Id = 2,
            Name = "corrupted-torrent",
            InfoHash = "2222333344445555666677778888999900001111",
            PieceCount = 1,
            PieceLength = 16384,
            TotalSize = 16384,
            PieceHashes = expectedHash,
            Status = TorrentStatus.Downloading
        };

        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            MatchedTorrent = torrent
        };
        _connections.Add(conn);

        var corruptedData = (byte[])pieceData.Clone();
        corruptedData[0] ^= 0xFF;

        var payload = new byte[8 + corruptedData.Length];
        Buffer.BlockCopy(corruptedData, 0, payload, 8, corruptedData.Length);

        var message = new PeerMessage
        {
            Type = PeerMessageType.Piece,
            Payload = payload
        };

        InvokeHandleMessage(conn, message, torrent);

        Assert.That(conn.CorruptionCount, Is.EqualTo(1));
        Assert.That(pieceCache.ContainsPiece(torrent.Id, 0), Is.False);
    }

    [Test]
    public void HandleMessage_Piece_exceeding_corruption_threshold_disconnects_peer()
    {
        var pieceCache = new PieceCache();
        _server.PieceCache = pieceCache;

        var pieceData = new byte[16384];
        new Random(42).NextBytes(pieceData);
        var expectedHash = SHA1.HashData(pieceData);

        var torrent = new Torrent
        {
            Id = 3,
            Name = "disconnect-torrent",
            InfoHash = "3333444455556666777788889999000011112222",
            PieceCount = 1,
            PieceLength = 16384,
            TotalSize = 16384,
            PieceHashes = expectedHash,
            Status = TorrentStatus.Downloading
        };

        var ms = new MemoryStream();
        var conn = new PeerConnection(ms, "127.0.0.1", 6881)
        {
            MatchedTorrent = torrent,
            CorruptionCount = 2
        };
        _connections.Add(conn);

        var corruptedData = (byte[])pieceData.Clone();
        corruptedData[0] ^= 0xFF;

        var payload = new byte[8 + corruptedData.Length];
        Buffer.BlockCopy(corruptedData, 0, payload, 8, corruptedData.Length);

        var message = new PeerMessage
        {
            Type = PeerMessageType.Piece,
            Payload = payload
        };

        InvokeHandleMessage(conn, message, torrent);

        Assert.That(conn.CorruptionCount, Is.EqualTo(3));
        _connectionManager.Received(1).Remove(conn);
    }

    [Test]
    public void ConnectToPeer_should_reject_outgoing_connection_when_ForceProxy_is_true_and_proxy_is_disabled()
    {
        _configService.ForceProxy.Returns(true);
        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(false);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            proxySettingsProvider: proxySettingsProvider);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ForceProxyTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);

        Assert.That(listener.Pending(), Is.False);
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);
    }

    [Test]
    public void ConnectToPeer_should_reject_outgoing_connection_when_ForceProxy_is_true_and_proxy_is_null()
    {
        _configService.ForceProxy.Returns(true);

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        _listeners.Add(listener);
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            proxySettingsProvider: null);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ForceProxyTorrentNull",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = port,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);

        Assert.That(listener.Pending(), Is.False);
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);
    }

    [Test]
    public void ConnectToPeer_should_not_attempt_utp_when_ForceProxy_is_true()
    {
        _configService.ForceProxy.Returns(true);

        var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        _listeners.Add(proxyListener);
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(true);
        proxySettingsProvider.Type.Returns(ProxyType.Socks5);
        proxySettingsProvider.Host.Returns("127.0.0.1");
        proxySettingsProvider.Port.Returns(proxyPort);

        var proxyServerTask = Task.Run(() =>
        {
            try
            {
                var client = proxyListener.AcceptTcpClient();
                _clients.Add(client);
                client.Close();
            }
            catch
            {
                // Best-effort test cleanup
            }
        });

        var utpManager = Substitute.For<IUtpManager>();
        utpManager.IsEnabled.Returns(true);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager,
            proxySettingsProvider: proxySettingsProvider);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ForceProxyUtpTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = 12345,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);
        proxyServerTask.Wait(TimeSpan.FromSeconds(3));

        utpManager.DidNotReceive().CreateConnection();
    }

    [Test]
    public void ConnectToPeer_when_proxy_handshake_fails_does_not_fallback_to_unproxied_connections()
    {
        _configService.ForceProxy.Returns(true);

        var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        _listeners.Add(proxyListener);
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var peerListener = new TcpListener(IPAddress.Loopback, 0);
        peerListener.Start();
        _listeners.Add(peerListener);
        var peerPort = ((IPEndPoint)peerListener.LocalEndpoint).Port;

        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(true);
        proxySettingsProvider.Type.Returns(ProxyType.Socks5);
        proxySettingsProvider.Host.Returns("127.0.0.1");
        proxySettingsProvider.Port.Returns(proxyPort);

        var proxyServerTask = Task.Run(() =>
        {
            try
            {
                var client = proxyListener.AcceptTcpClient();
                _clients.Add(client);
                // Immediately close client to simulate failed proxy handshake
                client.Close();
            }
            catch
            {
                // Best-effort test cleanup
            }
        });

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            proxySettingsProvider: proxySettingsProvider);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "HandshakeFailTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = peerPort,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);
        proxyServerTask.Wait(TimeSpan.FromSeconds(3));

        Assert.That(peerListener.Pending(), Is.False);
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
        _peerDiscovery.Received().MarkAttempted(torrent.InfoHash, candidate.Ip, candidate.Port, false);
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_reject_connection_when_ForceProxy_is_true()
    {
        _configService.ForceProxy.Returns(true);

        var conn = Substitute.For<IUtpConnection>();
        conn.IsConnected.Returns(true);
        conn.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Loopback, 12345));

        await _server.ProcessIncomingUtpConnectionAsync(conn);

        conn.Received().Dispose();
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
    }

    [Test]
    public void ConnectToPeer_should_not_attempt_utp_when_proxy_is_enabled_without_ForceProxy()
    {
        _configService.ForceProxy.Returns(false);

        var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        _listeners.Add(proxyListener);
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(true);
        proxySettingsProvider.Type.Returns(ProxyType.Socks5);
        proxySettingsProvider.Host.Returns("127.0.0.1");
        proxySettingsProvider.Port.Returns(proxyPort);

        var proxyServerTask = Task.Run(() =>
        {
            try
            {
                var client = proxyListener.AcceptTcpClient();
                _clients.Add(client);
                client.Close();
            }
            catch
            {
                // Best-effort test cleanup
            }
        });

        var utpManager = Substitute.For<IUtpManager>();
        utpManager.IsEnabled.Returns(true);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager,
            proxySettingsProvider: proxySettingsProvider);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ProxyUtpTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = 12345,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);
        proxyServerTask.Wait(TimeSpan.FromSeconds(3));

        utpManager.DidNotReceive().CreateConnection();
    }

    [Test]
    public void ConnectToPeer_should_route_via_proxied_tcp_when_proxy_is_enabled_without_ForceProxy()
    {
        _configService.ForceProxy.Returns(false);

        var proxyListener = new TcpListener(IPAddress.Loopback, 0);
        proxyListener.Start();
        _listeners.Add(proxyListener);
        var proxyPort = ((IPEndPoint)proxyListener.LocalEndpoint).Port;

        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(true);
        proxySettingsProvider.Type.Returns(ProxyType.Socks5);
        proxySettingsProvider.Host.Returns("127.0.0.1");
        proxySettingsProvider.Port.Returns(proxyPort);

        var utpManager = Substitute.For<IUtpManager>();
        utpManager.IsEnabled.Returns(true);

        var proxyAccepted = new ManualResetEventSlim(false);
        var proxyServerTask = Task.Run(() =>
        {
            try
            {
                var client = proxyListener.AcceptTcpClient();
                _clients.Add(client);
                proxyAccepted.Set();
                client.Close();
            }
            catch
            {
                // Best-effort test cleanup
            }
        });

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            utpManager: utpManager,
            proxySettingsProvider: proxySettingsProvider);

        var torrent = new Torrent
        {
            Id = 1,
            InfoHash = "0102030405060708091011121314151617181920",
            Name = "ProxyTcpTorrent",
            PieceCount = 10
        };

        var candidate = new DiscoveredPeer
        {
            Ip = "127.0.0.1",
            Port = 54321,
            Source = "tracker"
        };

        InvokeConnectToPeer(server, torrent, candidate);
        proxyServerTask.Wait(TimeSpan.FromSeconds(3));

        utpManager.DidNotReceive().CreateConnection();
        Assert.That(proxyAccepted.IsSet, Is.True);
    }

    [Test]
    public async Task ProcessIncomingUtpConnectionAsync_should_reject_connection_when_proxy_is_enabled_without_ForceProxy()
    {
        _configService.ForceProxy.Returns(false);
        var proxySettingsProvider = Substitute.For<IProxySettingsProvider>();
        proxySettingsProvider.IsEnabled.Returns(true);

        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            proxySettingsProvider: proxySettingsProvider);

        var conn = Substitute.For<IUtpConnection>();
        conn.IsConnected.Returns(true);
        conn.RemoteEndPoint.Returns(new IPEndPoint(IPAddress.Loopback, 12345));

        await server.ProcessIncomingUtpConnectionAsync(conn);

        conn.Received().Dispose();
        _connectionManager.DidNotReceive().Add(Arg.Any<PeerConnection>());
    }

    [Test]
    public async Task HandleInboundPeerConnectionAsync_should_dispose_connection_when_handshake_fails()
    {
        var conn = CreateTestConnection();
        var method = typeof(PeerServer).GetMethod("HandleInboundPeerConnectionAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;

        var task = (Task)method.Invoke(_server, new object[] { conn, CancellationToken.None, null, null })!;
        await task;

        Assert.That(conn.IsDisposed, Is.True);
        Assert.That(conn.IsConnected, Is.False);
    }

    [Test]
    public async Task HandleInboundPeerConnectionAsync_should_dispose_connection_when_quota_exceeded()
    {
        var conn = CreateTestConnection();
        conn.InfoHash = "0102030405060708091011121314151617181920";

        var torrent = new Torrent { Id = 1, InfoHash = conn.InfoHash };
        _torrentService.GetByInfoHash(conn.InfoHash).Returns(torrent);

        _connectionManager.TryReserveSlot(conn.InfoHash, true, out _).Returns(false);

        var handshakeField = typeof(PeerConnection).GetField("_receivedHandshake", BindingFlags.NonPublic | BindingFlags.Instance);
        handshakeField?.SetValue(conn, true);

        var method = typeof(PeerServer).GetMethod("HandleInboundPeerConnectionAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var task = (Task)method.Invoke(_server, new object[] { conn, CancellationToken.None, null, null })!;
        await task;

        Assert.That(conn.IsDisposed, Is.True);
        Assert.That(conn.IsConnected, Is.False);
    }

    [Test]
    public void ResolveHandshakeIdentity_matches_announce_peer_id_for_per_torrent_profile_and_anonymous_mode()
    {
        var factory = Substitute.For<NzbDrone.Core.Simulation.ClientBehavior.IClientProfileFactory>();
        factory.GetAvailableProviders().Returns(new List<NzbDrone.Core.Simulation.ClientBehavior.IClientProfile>());
        _configService.ClientBehaviorEngineEnabled.Returns(false);
        _configService.AnonymousMode.Returns(true);
        _configService.PrimaryClient.Returns("qBittorrent");

        var simulator = new NzbDrone.Core.Simulation.ClientBehavior.ClientBehaviorSimulator(_configService, factory);
        var server = new PeerServer(
            _configService,
            _torrentService,
            _connectionManager,
            _peerDiscovery,
            _multiTracker,
            clientBehaviorSimulator: simulator,
            clientProfileFactory: factory);

        var torrent = new Torrent
        {
            Id = 9,
            InfoHash = "0123456789abcdef0123456789abcdef01234567",
            ClientProfile = "Deluge",
            IsPrivate = false
        };

        var method = typeof(PeerServer).GetMethod("ResolveHandshakeIdentity", BindingFlags.NonPublic | BindingFlags.Instance);
        var first = (NzbDrone.Core.Simulation.ClientBehavior.TorrentWireIdentity)method.Invoke(server, new object[] { torrent });
        var second = (NzbDrone.Core.Simulation.ClientBehavior.TorrentWireIdentity)method.Invoke(server, new object[] { torrent });

        var announced = NzbDrone.Core.Simulation.ClientBehavior.TorrentWireIdentityResolver.Resolve(
            torrent.InfoHash,
            torrent.IsPrivate,
            torrent.ClientProfile,
            _configService,
            simulator,
            factory,
            new ConcurrentDictionary<string, (string PeerId, string AnnounceKey)>());

        Assert.That(first.PeerId, Is.EqualTo(second.PeerId));
        Assert.That(first.AnnounceKey, Is.EqualTo(second.AnnounceKey));
        Assert.That(first.PeerId, Is.EqualTo(announced.PeerId));
        Assert.That(first.AnnounceKey, Is.EqualTo(announced.AnnounceKey));
        Assert.That(first.PeerId, Does.StartWith("-DE2030-"));
        Assert.That(first.PeerId, Is.Not.EqualTo("-SD1000-000000000000"));
        Assert.That(first.PeerId, Has.Length.EqualTo(20));
        Assert.That(first.Profile.Name, Does.Contain("Deluge"));

        var handshake = PeerConnection.BuildHandshake(torrent.InfoHash, first.PeerId, torrent.IsPrivate, first.Profile);
        var handshakePeerId = Encoding.ASCII.GetString(handshake, 48, 20);
        Assert.That(handshakePeerId, Is.EqualTo(first.PeerId));

        server.Dispose();
    }

    private static SemaphoreSlim GetRebindSignal(PeerServer server)
    {
        return (SemaphoreSlim)typeof(PeerServer)
            .GetField("_rebindSignal", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(server)!;
    }
}
