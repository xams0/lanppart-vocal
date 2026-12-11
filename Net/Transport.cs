using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace LanppartVocal.Net;

/// <summary>Socket UDP voix : envoi direct en unicast vers chaque pair, réception sur un thread dédié.</summary>
public sealed class VoiceSocket : IDisposable
{
    private const int SIO_UDP_CONNRESET = -1744830452;
    private readonly Socket _sock;
    private readonly Thread _rx;
    private volatile bool _running = true;
    private readonly Action<ReadOnlySpan<byte>, SocketAddress> _onPacket;

    public int Port { get; }

    public VoiceSocket(Action<ReadOnlySpan<byte>, SocketAddress> onPacket)
    {
        _onPacket = onPacket;
        _sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        // Sans ça, Windows remonte des erreurs "connexion réinitialisée" sur UDP quand un pair disparaît.
        try { _sock.IOControl(SIO_UDP_CONNRESET, new byte[] { 0 }, null); } catch { }
        _sock.ReceiveBufferSize = 1 << 20;
        _sock.SendBufferSize = 1 << 20;
        _sock.Bind(new IPEndPoint(IPAddress.Any, 0));
        Port = ((IPEndPoint)_sock.LocalEndPoint!).Port;
        _rx = new Thread(RxLoop) { IsBackground = true, Name = "LV-VoiceRx", Priority = ThreadPriority.Highest };
        _rx.Start();
    }

    public void Send(ReadOnlySpan<byte> data, SocketAddress to)
    {
        try { _sock.SendTo(data, SocketFlags.None, to); } catch { }
    }

    private void RxLoop()
    {
        var buf = new byte[2048];
        var from = new SocketAddress(AddressFamily.InterNetwork);
        while (_running)
        {
            int n;
            try { n = _sock.ReceiveFrom(buf, SocketFlags.None, from); }
            catch (SocketException) { if (!_running) break; continue; }
            catch (ObjectDisposedException) { break; }
            if (n > 0) _onPacket(new ReadOnlySpan<byte>(buf, 0, n), from);
        }
    }

    public void Dispose()
    {
        _running = false;
        _sock.Dispose();
    }
}

public sealed class Beacon
{
    public string T { get; set; } = "hello"; // hello | bye | move
    public uint Id { get; set; }
    public string Name { get; set; } = "";
    public string Color { get; set; } = "";
    public int Port { get; set; }
    public string? Ch { get; set; }
    public bool Mute { get; set; }
    public bool Deaf { get; set; }
    public double TxMs { get; set; }
    public string Codec { get; set; } = "";
    public bool Ns { get; set; }
    /// <summary>1.0 / 1.1 : noms des salons (ignoré désormais, gardé pour lire les anciennes versions).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Channels { get; set; }
    // 1.2+
    public string? Team { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<LanppartVocal.Engine.VoiceChannel>? Rooms { get; set; }
    /// <summary>« move » : joueur à déplacer et salon de destination.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public uint Target { get; set; }
    // 1.3+ : port TCP de synchronisation et empreinte de chaque salon textuel accessible.
    public int Sp { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<string, string>? Chat { get; set; }
    /// <summary>Photo de profil (nom seulement ; l'image se demande en TCP).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Av { get; set; }
}

/// <summary>
/// Découverte automatique des pairs sur le LAN par broadcast UDP (aucun serveur).
/// Chaque instance annonce son état toutes les secondes.
/// </summary>
public sealed class Discovery : IDisposable
{
    private readonly Socket _sock;
    private readonly int _port;
    private readonly Thread _rx;
    private volatile bool _running = true;
    private readonly Action<Beacon, IPAddress> _onBeacon;
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public Discovery(int port, Action<Beacon, IPAddress> onBeacon)
    {
        _port = port;
        _onBeacon = onBeacon;
        _sock = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        _sock.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        _sock.EnableBroadcast = true;
        _sock.Bind(new IPEndPoint(IPAddress.Any, port));
        _rx = new Thread(RxLoop) { IsBackground = true, Name = "LV-Discovery" };
        _rx.Start();
    }

    public void Announce(Beacon b)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(b, JsonOpts);
        foreach (var addr in BroadcastAddresses())
        {
            try { _sock.SendTo(data, new IPEndPoint(addr, _port)); } catch { }
        }
    }

    /// <summary>Adresses de broadcast de chaque carte réseau active + loopback (tests sur un même PC).</summary>
    private static IEnumerable<IPAddress> BroadcastAddresses()
    {
        var list = new HashSet<IPAddress> { IPAddress.Broadcast, IPAddress.Loopback };
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                    var ip = ua.Address.GetAddressBytes();
                    var mask = ua.IPv4Mask.GetAddressBytes();
                    var bc = new byte[4];
                    for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                    list.Add(new IPAddress(bc));
                }
            }
        }
        catch { }
        return list;
    }

    private void RxLoop()
    {
        var buf = new byte[65536];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        while (_running)
        {
            int n;
            try { n = _sock.ReceiveFrom(buf, ref from); }
            catch (SocketException) { if (!_running) break; continue; }
            catch (ObjectDisposedException) { break; }
            try
            {
                var b = JsonSerializer.Deserialize<Beacon>(new ReadOnlySpan<byte>(buf, 0, n), JsonOpts);
                if (b != null && b.Id != 0) _onBeacon(b, ((IPEndPoint)from).Address);
            }
            catch { }
        }
    }

    public void Dispose()
    {
        _running = false;
        _sock.Dispose();
    }

    public static string Utf8(ReadOnlySpan<byte> b) => Encoding.UTF8.GetString(b);
}
