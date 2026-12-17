using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;

namespace MirrorHub.Core.Adb;

/// <summary>
/// Lightweight mDNS advertiser & pairing server for Android 11+ Native ADB QR pairing.
/// When Android's "Pair device with QR code" scanner reads `WIFI:T:ADB;S:<serviceName>;P:<pairingCode>;;`,
/// it queries mDNS on 224.0.0.251:5353 for `_adb-pairing._tcp.local.` matching <serviceName>.
/// This class advertises our local endpoint over mDNS and coordinates ADB pairing.
/// </summary>
public sealed class AdbMdnsPairingServer : IAsyncDisposable
{
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("224.0.0.251");
    private const int MulticastPort = 5353;

    private readonly string _serviceName;
    private readonly string _pairingCode;
    private readonly AdbService _adbService;
    private readonly CancellationTokenSource _cts = new();

    private UdpClient? _mdnsClient;
    private TcpListener? _tcpListener;
    private Task? _announceTask;
    private Task? _listenTask;

    public int Port { get; private set; }
    public bool IsRunning { get; private set; }

    public event EventHandler<string>? PairSuccess;
    public event EventHandler<string>? PairFailed;

    public AdbMdnsPairingServer(string serviceName, string pairingCode, AdbService adbService)
    {
        _serviceName = serviceName;
        _pairingCode = pairingCode;
        _adbService = adbService;
    }

    /// <summary>
    /// Starts local TCP listener and mDNS multicast announcements on 224.0.0.251:5353.
    /// </summary>
    public void Start()
    {
        if (IsRunning) return;

        // Bind TCP listener to an ephemeral port
        _tcpListener = new TcpListener(IPAddress.Any, 0);
        _tcpListener.Start();
        Port = ((IPEndPoint)_tcpListener.LocalEndpoint).Port;

        // Bind mDNS UDP socket with SO_REUSEADDR enabled before Bind
        try
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, MulticastPort));

            _mdnsClient = new UdpClient { Client = socket };
            _mdnsClient.JoinMulticastGroup(MulticastAddress);
        }
        catch
        {
            // Fall back to unbound ephemeral client if 5353 is locked by system services
            _mdnsClient = new UdpClient();
        }

        IsRunning = true;

        // Start background tasks
        _announceTask = Task.Run(() => AnnounceLoopAsync(_cts.Token));
        _listenTask = Task.Run(() => ListenConnectionsAsync(_cts.Token));
    }

    private async Task AnnounceLoopAsync(CancellationToken ct)
    {
        var localIp = GetLocalIpAddress();
        if (localIp == null) return;

        var packet = BuildMdnsResponsePacket(_serviceName, Port, localIp);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (_mdnsClient != null)
                {
                    var endpoint = new IPEndPoint(MulticastAddress, MulticastPort);
                    await _mdnsClient.SendAsync(packet, packet.Length, endpoint);
                }
            }
            catch { }

            try
            {
                await Task.Delay(1000, ct);
            }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task ListenConnectionsAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _tcpListener != null)
        {
            try
            {
                var client = await _tcpListener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleIncomingPairingAsync(client, ct), ct);
            }
            catch (OperationCanceledException) { break; }
            catch { }
        }
    }

    private async Task HandleIncomingPairingAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            var remoteEndpoint = client.Client.RemoteEndPoint as IPEndPoint;
            if (remoteEndpoint == null) return;

            string phoneIp = remoteEndpoint.Address.ToString();

            // Try resolving the phone's true mDNS pairing port first
            string? pairHostPort = await DiscoverPairingHostPortAsync(phoneIp, ct);
            if (string.IsNullOrEmpty(pairHostPort))
            {
                pairHostPort = $"{phoneIp}:{remoteEndpoint.Port}";
            }

            try
            {
                var (success, output) = await _adbService.PairAsync(pairHostPort, _pairingCode, ct);
                if (success)
                {
                    PairSuccess?.Invoke(this, pairHostPort);
                }
                else
                {
                    // If initial attempt failed, retry with ephemeral remote port directly
                    var (retryOk, retryOut) = await _adbService.PairAsync($"{phoneIp}:{remoteEndpoint.Port}", _pairingCode, ct);
                    if (retryOk)
                    {
                        PairSuccess?.Invoke(this, $"{phoneIp}:{remoteEndpoint.Port}");
                    }
                    else
                    {
                        PairFailed?.Invoke(this, output);
                    }
                }
            }
            catch (Exception ex)
            {
                PairFailed?.Invoke(this, ex.Message);
            }
        }
    }

    private async Task<string?> DiscoverPairingHostPortAsync(string phoneIp, CancellationToken ct)
    {
        for (int i = 0; i < 6; i++)
        {
            var mdnsServices = await _adbService.GetMdnsServicesAsync(ct);
            if (!string.IsNullOrWhiteSpace(mdnsServices))
            {
                var lines = mdnsServices.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                foreach (var line in lines)
                {
                    if (line.Contains("_adb-pairing", StringComparison.OrdinalIgnoreCase) && line.Contains(phoneIp))
                    {
                        var match = System.Text.RegularExpressions.Regex.Match(line, $@"{System.Text.RegularExpressions.Regex.Escape(phoneIp)}:(\d+)");
                        if (match.Success)
                        {
                            return match.Value;
                        }
                    }
                }
            }
            await Task.Delay(300, ct);
        }
        return null;
    }

    private static IPAddress? GetLocalIpAddress()
    {
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up ||
                ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                continue;

            var props = ni.GetIPProperties();
            foreach (var unicast in props.UnicastAddresses)
            {
                if (unicast.Address.AddressFamily == AddressFamily.InterNetwork &&
                    !IPAddress.IsLoopback(unicast.Address))
                {
                    return unicast.Address;
                }
            }
        }
        return null;
    }

    private static byte[] BuildMdnsResponsePacket(string serviceName, int port, IPAddress localIp)
    {
        // Simple mDNS PTR + SRV + A record packet for _adb-pairing._tcp.local.
        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms);

        // Transaction ID (0) & Flags (0x8400 = Response, Authoritative)
        bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((byte)0x84); bw.Write((byte)0x00);

        // Questions: 0, Answer RRs: 1, Authority RRs: 0, Additional RRs: 2
        bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((byte)0); bw.Write((byte)1);
        bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((byte)0); bw.Write((byte)2);

        // 1. Answer Record: PTR Record
        // Name: _adb-pairing._tcp.local
        WriteDnsName(bw, "_adb-pairing._tcp.local");
        bw.Write((byte)0); bw.Write((byte)12); // Type PTR
        bw.Write((byte)0); bw.Write((byte)1);  // Class IN
        bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)120); // TTL 120s

        var ptrDataMs = new MemoryStream();
        using (var ptrBw = new BinaryWriter(ptrDataMs))
        {
            WriteDnsName(ptrBw, $"{serviceName}._adb-pairing._tcp.local");
        }
        var ptrBytes = ptrDataMs.ToArray();
        bw.Write((byte)0); bw.Write((byte)ptrBytes.Length);
        bw.Write(ptrBytes);

        // 2. Additional Record 1: SRV Record
        WriteDnsName(bw, $"{serviceName}._adb-pairing._tcp.local");
        bw.Write((byte)0); bw.Write((byte)33); // Type SRV
        bw.Write((byte)0); bw.Write((byte)1);  // Class IN
        bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)120); // TTL 120s

        var srvDataMs = new MemoryStream();
        using (var srvBw = new BinaryWriter(srvDataMs))
        {
            srvBw.Write((byte)0); srvBw.Write((byte)0); // Priority 0
            srvBw.Write((byte)0); srvBw.Write((byte)0); // Weight 0
            srvBw.Write((byte)(port >> 8)); srvBw.Write((byte)(port & 0xFF)); // Port
            WriteDnsName(srvBw, $"{serviceName}.local");
        }
        var srvBytes = srvDataMs.ToArray();
        bw.Write((byte)0); bw.Write((byte)srvBytes.Length);
        bw.Write(srvBytes);

        // 3. Additional Record 2: A Record
        WriteDnsName(bw, $"{serviceName}.local");
        bw.Write((byte)0); bw.Write((byte)1);  // Type A
        bw.Write((byte)0); bw.Write((byte)1);  // Class IN
        bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)0); bw.Write((byte)120); // TTL 120s
        bw.Write((byte)0); bw.Write((byte)4);  // Data Length 4
        bw.Write(localIp.GetAddressBytes());

        return ms.ToArray();
    }

    private static void WriteDnsName(BinaryWriter bw, string name)
    {
        var parts = name.Split('.');
        foreach (var part in parts)
        {
            var bytes = Encoding.UTF8.GetBytes(part);
            bw.Write((byte)bytes.Length);
            bw.Write(bytes);
        }
        bw.Write((byte)0); // Terminating null byte
    }

    public async ValueTask DisposeAsync()
    {
        if (!IsRunning) return;
        IsRunning = false;

        _cts.Cancel();

        try { _tcpListener?.Stop(); } catch { }
        try { _mdnsClient?.Close(); _mdnsClient?.Dispose(); } catch { }

        if (_announceTask != null) try { await _announceTask; } catch { }
        if (_listenTask != null) try { await _listenTask; } catch { }

        _cts.Dispose();
    }
}
