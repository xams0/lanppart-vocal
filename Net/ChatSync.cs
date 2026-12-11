using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using LanppartVocal.Engine;

namespace LanppartVocal.Net;

/// <summary>Requête de synchronisation des salons textuels (TCP, PC à PC).</summary>
public sealed class SyncRequest
{
    public string Op { get; set; } = "";          // sync | push | img
    public string? Ch { get; set; }
    public string? Team { get; set; }
    public long Since { get; set; }
    public List<string>? Ids { get; set; }
    public List<ChatMessage>? Msgs { get; set; }
    public string? Img { get; set; }
}

public sealed class SyncReply
{
    public List<ChatMessage>? Msgs { get; set; }
    public List<string>? Want { get; set; }
    public long Since { get; set; }
    public string? Err { get; set; }
}

/// <summary>Trames TCP : longueur sur 4 octets + contenu (JSON ou octets bruts d'une image).</summary>
public static class Frames
{
    public const int MaxFrame = 16 * 1024 * 1024;

    public static async Task Write(Stream s, byte[] data, CancellationToken ct)
    {
        await s.WriteAsync(BitConverter.GetBytes(data.Length), ct);
        await s.WriteAsync(data, ct);
        await s.FlushAsync(ct);
    }

    public static async Task<byte[]?> Read(Stream s, CancellationToken ct)
    {
        var len = new byte[4];
        if (!await ReadExact(s, len, ct)) return null;
        int n = BitConverter.ToInt32(len);
        if (n < 0 || n > MaxFrame) return null;
        var b = new byte[n];
        return await ReadExact(s, b, ct) ? b : null;
    }

    private static async Task<bool> ReadExact(Stream s, byte[] b, CancellationToken ct)
    {
        int o = 0;
        while (o < b.Length)
        {
            int r = await s.ReadAsync(b.AsMemory(o), ct);
            if (r == 0) return false;
            o += r;
        }
        return true;
    }

    public static Task WriteJson<T>(Stream s, T o, CancellationToken ct) => Write(s, JsonSerializer.SerializeToUtf8Bytes(o), ct);

    public static async Task<T?> ReadJson<T>(Stream s, CancellationToken ct) where T : class
    {
        var b = await Read(s, ct);
        if (b == null) return null;
        try { return JsonSerializer.Deserialize<T>(b); } catch { return null; }
    }
}

/// <summary>Petit serveur TCP qui répond aux autres PC (historique et images). Port choisi par Windows, annoncé dans la balise.</summary>
public sealed class SyncServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly Func<Stream, IPAddress, CancellationToken, Task> _handle;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _slots = new(8);
    public int Port { get; }

    public SyncServer(Func<Stream, IPAddress, CancellationToken, Task> handle)
    {
        _handle = handle;
        _listener = new TcpListener(IPAddress.Any, 0);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(Loop);
    }

    private async Task Loop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); }
            catch { if (_cts.IsCancellationRequested) break; continue; }
            if (!_slots.Wait(0)) { c.Dispose(); continue; }
            _ = Task.Run(async () =>
            {
                try
                {
                    using (c)
                    {
                        using var to = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                        to.CancelAfter(TimeSpan.FromSeconds(60));
                        c.NoDelay = true;
                        var remote = ((IPEndPoint)c.Client.RemoteEndPoint!).Address;
                        await _handle(c.GetStream(), remote, to.Token);
                    }
                }
                catch { }
                finally { _slots.Release(); }
            });
        }
    }

    public static async Task<TcpClient> ConnectAsync(IPEndPoint ep, CancellationToken ct)
    {
        var tcp = new TcpClient { NoDelay = true };
        using var to = CancellationTokenSource.CreateLinkedTokenSource(ct);
        to.CancelAfter(TimeSpan.FromSeconds(3));
        try { await tcp.ConnectAsync(ep, to.Token); }
        catch { tcp.Dispose(); throw; }
        return tcp;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _listener.Stop(); } catch { }
    }
}
