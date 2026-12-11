using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Concentus;
using Concentus.Enums;
using LanppartVocal.Audio;
using LanppartVocal.Net;

namespace LanppartVocal.Engine;

public sealed class Peer
{
    public uint Id;
    public string Name = "";
    public string Color = "#888";
    public IPEndPoint Endpoint = new(IPAddress.Loopback, 0);
    public SocketAddress Address = new IPEndPoint(IPAddress.Loopback, 0).Serialize();
    public long AddressSeenTicks;
    public string? Channel;
    public string? Team;
    public bool Muted, Deafened, Ns;
    public double TxMs;
    public string Codec = "";
    public long LastSeenTicks;
    public double RttMs = -1;
    public float Volume = 1f;
    public bool LocalMute;
    public PeerStream Stream = null!;
}

public sealed record ChatMessage(string Id, uint From, string Name, string Color, string Text, long Ts);

/// <summary>
/// Cœur de l'app : capture → (réduction de bruit) → gate (VAD / push-to-talk) →
/// encodage → UDP direct vers chaque pair du salon. En réception : jitter buffer
/// par pair → mix → rendu. Aucun serveur, aucune connexion internet.
/// </summary>
public sealed class VoiceEngine : IDisposable
{
    public AppSettings Settings { get; }
    private readonly object _lock = new();
    private readonly Dictionary<uint, Peer> _peers = new();
    private volatile Peer[] _snapshot = Array.Empty<Peer>();
    private VoiceSocket? _voice;
    private Discovery? _discovery;
    private WasapiCapture? _capture;
    private WasapiRender? _render;
    private System.Threading.Timer? _timer;
    private readonly PeerStream _selfStream;
    private readonly List<ChatMessage> _chat = new();
    private readonly HashSet<string> _chatIds = new();

    // État local
    public string? Channel { get; private set; }
    public volatile bool Loopback;
    public string? AudioError { get; private set; }
    public StreamInfo? CaptureInfo => _capture?.Info;
    public StreamInfo? RenderInfo => _render?.Info;
    public double RenderQueueMs => _render?.QueueMs ?? 0;
    public bool NoiseAvailable { get; }

    public event Action<ChatMessage>? ChatReceived;
    /// <summary>Quelqu'un nous a déplacé (nom de l'auteur, nom du salon).</summary>
    public event Action<string, string>? Moved;
    private long _maxVersion;

    // Pipeline d'entrée (thread capture uniquement)
    private NoiseSuppressor? _ns;
    private IOpusEncoder? _opus;
    private float[] _nsOut = new float[4096];
    private readonly float[] _opusAccum = new float[120];
    private int _opusFill;
    private readonly short[] _opusPcm = new short[120];
    private readonly byte[] _packet = new byte[1500];
    private uint _seq;
    private bool _wasSending;
    private long _gateHoldUntil;
    private long _pttReleaseAt;
    public volatile float InputLevelDb = -100;
    public volatile bool SelfSpeaking;
    public volatile bool Transmitting;
    private long _lastSpeakTicks;

    private readonly float[] _mix = new float[16384];

    public VoiceEngine(AppSettings settings)
    {
        Settings = settings;
        _selfStream = new PeerStream(settings.JitterBaseMs);
        NoiseAvailable = NoiseSuppressor.IsAvailable();
        if (!NoiseAvailable) Settings.NoiseSuppression = false;
    }

    public void Start()
    {
        NativeMethods.timeBeginPeriod(1);
        _voice = new VoiceSocket(OnVoicePacket);
        _discovery = new Discovery(Settings.DiscoveryPort, OnBeacon);
        StartAudio();
        // À chaque lancement on arrive dans « Général ».
        if (Live(ChannelBook.GeneralId) != null) Channel = ChannelBook.GeneralId;
        foreach (var c in Settings.VoiceChannels) _maxVersion = Math.Max(_maxVersion, c.V);
        _timer = new System.Threading.Timer(_ => Tick(), null, 0, 1000);
    }

    // ------------------------------------------------------------------ Audio

    public void StartAudio()
    {
        StopAudio();
        AudioError = null;
        ConfigurePipeline();
        try
        {
            _render = new WasapiRender(Settings.OutputDeviceId, Settings.LowLatencyEngine, Settings.ExclusiveRender, Mix);
            _render.Start();
        }
        catch (Exception ex) { AudioError = "Sortie : " + ex.Message; _render?.Dispose(); _render = null; }
        try
        {
            _capture = new WasapiCapture(Settings.InputDeviceId, Settings.LowLatencyEngine, Settings.ExclusiveCapture, OnCaptured);
            _capture.Start();
        }
        catch (Exception ex) { AudioError = (AudioError == null ? "" : AudioError + " / ") + "Micro : " + ex.Message; _capture?.Dispose(); _capture = null; }
    }

    private void StopAudio()
    {
        _capture?.Dispose(); _capture = null;
        _render?.Dispose(); _render = null;
    }

    /// <summary>(Re)crée encodeur et réduction de bruit selon les réglages. Appelé avec l'audio arrêté.</summary>
    private void ConfigurePipeline()
    {
        _ns?.Dispose();
        _ns = Settings.NoiseSuppression && NoiseAvailable ? new NoiseSuppressor() : null;
        _opus = null;
        if (Settings.Codec == "opus")
        {
            var enc = OpusCodecFactory.CreateEncoder(48000, 1, OpusApplication.OPUS_APPLICATION_RESTRICTED_LOWDELAY);
            enc.Bitrate = Math.Clamp(Settings.OpusBitrate, 16000, 256000);
            enc.Complexity = 5;
            enc.UseVBR = true;
            _opus = enc;
        }
        _opusFill = 0;
        _wasSending = false;
        foreach (var p in _snapshot) p.Stream.SetBase(Settings.JitterBaseMs);
        _selfStream.SetBase(Settings.JitterBaseMs);
    }

    /// <summary>Latence côté émission (capture + traitement + encodage), annoncée aux autres.</summary>
    public double TxLatencyMs
    {
        get
        {
            double ms = CaptureInfo?.PeriodMs ?? 10;
            if (Settings.NoiseSuppression && NoiseAvailable) ms += 10;
            if (Settings.Codec == "opus") ms += 2.5 + 2.5; // trame 2,5 ms + lookahead
            return ms;
        }
    }

    private void OnCaptured(ReadOnlySpan<float> input)
    {
        long now = Stopwatch.GetTimestamp();
        float gain = (float)Settings.InputGain;

        ReadOnlySpan<float> block = input;
        if (_ns != null)
        {
            if (_nsOut.Length < input.Length + 960) _nsOut = new float[input.Length + 960];
            Span<float> tmp = input.Length <= 4096 ? stackalloc float[input.Length] : new float[input.Length];
            for (int i = 0; i < input.Length; i++) tmp[i] = input[i] * gain;
            int got = _ns.Process(tmp, _nsOut);
            if (got == 0) { UpdatePtt(now); return; }
            block = new ReadOnlySpan<float>(_nsOut, 0, got);
            gain = 1f;
        }

        // Niveau d'entrée
        float sum = 0;
        for (int i = 0; i < block.Length; i++) { float v = block[i] * gain; sum += v * v; }
        float rms = MathF.Sqrt(sum / Math.Max(1, block.Length));
        float db = rms > 1e-7f ? 20f * MathF.Log10(rms) : -100f;
        InputLevelDb = db;

        // Gate
        bool open;
        if (Settings.InputMode == "ptt")
        {
            open = UpdatePtt(now);
        }
        else
        {
            bool voice = db > Settings.VadThresholdDb && (_ns == null || _ns.VoiceProbability > 0.35f || db > Settings.VadThresholdDb + 15);
            if (voice) _gateHoldUntil = now + Stopwatch.Frequency * 3 / 10; // maintien 300 ms
            open = now < _gateHoldUntil;
        }

        bool send = open && !Settings.Muted && !Settings.Deafened && (Channel != null || Loopback);
        Transmitting = send;
        if (send && db > -60) _lastSpeakTicks = now;
        SelfSpeaking = send && now - _lastSpeakTicks < Stopwatch.Frequency / 6;

        if (!send)
        {
            if (_wasSending) { _wasSending = false; _opusFill = 0; }
            return;
        }

        bool start = !_wasSending;
        _wasSending = true;

        if (_opus == null) SendPcm(block, gain, start);
        else SendOpus(block, gain, start);
    }

    private bool UpdatePtt(long now)
    {
        if (Settings.InputMode != "ptt") return false;
        bool down = (NativeMethods.GetAsyncKeyState(Settings.PttKey) & 0x8000) != 0;
        if (down) _pttReleaseAt = now + (long)(Stopwatch.Frequency * Settings.PttReleaseMs / 1000.0);
        return down || now < _pttReleaseAt;
    }

    private void SendPcm(ReadOnlySpan<float> block, float gain, bool start)
    {
        // Paquets de 480 échantillons max (960 octets) : tient dans une trame Ethernet.
        int off = 0;
        while (off < block.Length)
        {
            int n = Math.Min(480, block.Length - off);
            var pkt = _packet.AsSpan();
            Proto.WriteHeader(pkt, Proto.TypeVoice, Settings.UserId, _seq++, Proto.CodecPcm16, start ? Proto.FlagStart : (byte)0, (ushort)n);
            var pay = pkt[Proto.HeaderSize..];
            for (int i = 0; i < n; i++)
            {
                float v = block[off + i] * gain;
                if (start) v *= Math.Min(1f, i / 96f);
                short s = (short)Math.Clamp((int)(v * 32767f), short.MinValue, short.MaxValue);
                pay[2 * i] = (byte)s;
                pay[2 * i + 1] = (byte)(s >> 8);
            }
            Broadcast(pkt[..(Proto.HeaderSize + n * 2)]);
            off += n;
            start = false;
        }
    }

    private void SendOpus(ReadOnlySpan<float> block, float gain, bool start)
    {
        for (int i = 0; i < block.Length; i++)
        {
            _opusAccum[_opusFill++] = block[i] * gain;
            if (_opusFill < 120) continue;
            _opusFill = 0;
            for (int k = 0; k < 120; k++) _opusPcm[k] = (short)Math.Clamp((int)(_opusAccum[k] * 32767f), short.MinValue, short.MaxValue);
            var pkt = _packet.AsSpan();
            int len;
            try { len = _opus!.Encode(_opusPcm, 120, pkt[Proto.HeaderSize..], pkt.Length - Proto.HeaderSize); }
            catch { continue; }
            Proto.WriteHeader(pkt, Proto.TypeVoice, Settings.UserId, _seq++, Proto.CodecOpus, start ? Proto.FlagStart : (byte)0, 120);
            start = false;
            Broadcast(pkt[..(Proto.HeaderSize + len)]);
        }
    }

    private void Broadcast(ReadOnlySpan<byte> pkt)
    {
        var voice = _voice;
        if (voice == null) return;
        var ch = Channel;
        if (ch != null)
        {
            foreach (var p in _snapshot)
                if (p.Channel == ch && !p.Deafened) voice.Send(pkt, p.Address);
        }
        if (Loopback) voice.Send(pkt, _selfAddress ??= new IPEndPoint(IPAddress.Loopback, voice.Port).Serialize());
    }
    private SocketAddress? _selfAddress;

    /// <summary>Thread de rendu : mixe tous les pairs du salon.</summary>
    private void Mix(Span<float> output)
    {
        output.Clear();
        if (!Settings.Deafened)
        {
            var ch = Channel;
            if (ch != null)
            {
                foreach (var p in _snapshot)
                    if (p.Channel == ch && !p.LocalMute) p.Stream.ReadAdd(output, p.Volume);
            }
            if (Loopback) _selfStream.ReadAdd(output, 1f);
        }
        float vol = (float)Settings.OutputVolume;
        for (int i = 0; i < output.Length; i++)
        {
            float v = output[i] * vol;
            // Limiteur doux pour éviter la saturation quand plusieurs personnes parlent.
            if (v > 0.9f) v = 0.9f + 0.1f * MathF.Tanh((v - 0.9f) * 10f);
            else if (v < -0.9f) v = -0.9f + 0.1f * MathF.Tanh((v + 0.9f) * 10f);
            output[i] = v;
        }
    }

    // ------------------------------------------------------------------ Réseau

    private void OnVoicePacket(ReadOnlySpan<byte> data, SocketAddress from)
    {
        if (!Proto.IsValid(data)) return;
        var h = new Proto.Header(data);
        switch (h.Type)
        {
            case Proto.TypeVoice:
                if (h.Sender == Settings.UserId) { if (Loopback) _selfStream.Push(h); return; }
                var peers = _snapshot;
                foreach (var p in peers)
                {
                    if (p.Id != h.Sender) continue;
                    if (p.Channel == Channel) p.Stream.Push(h);
                    return;
                }
                return;

            case Proto.TypePing:
            {
                var peer = Find(h.Sender);
                if (peer == null) return;
                Span<byte> pong = stackalloc byte[Proto.HeaderSize + 8];
                Proto.WriteHeader(pong, Proto.TypePong, Settings.UserId, h.Seq);
                h.Payload[..Math.Min(8, h.Payload.Length)].CopyTo(pong[Proto.HeaderSize..]);
                _voice?.Send(pong, peer.Address);
                return;
            }

            case Proto.TypePong:
            {
                var peer = Find(h.Sender);
                if (peer == null || h.Payload.Length < 8) return;
                long sent = BitConverter.ToInt64(h.Payload[..8]);
                double rtt = (Stopwatch.GetTimestamp() - sent) * 1000.0 / Stopwatch.Frequency;
                peer.RttMs = peer.RttMs < 0 ? rtt : peer.RttMs * 0.7 + rtt * 0.3;
                return;
            }

            case Proto.TypeChat:
            {
                try
                {
                    var msg = JsonSerializer.Deserialize<ChatMessage>(h.Payload);
                    if (msg != null) AddChat(msg);
                }
                catch { }
                return;
            }
        }
    }

    private Peer? Find(uint id)
    {
        foreach (var p in _snapshot) if (p.Id == id) return p;
        return null;
    }

    private void OnBeacon(Beacon b, IPAddress addr)
    {
        if (b.Id == Settings.UserId) return;
        long now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            if (b.T == "bye")
            {
                if (_peers.Remove(b.Id)) Publish();
                return;
            }
            if (b.T == "move")
            {
                if (b.Target == Settings.UserId && b.Ch != null && b.Ch != Channel)
                {
                    string who = _peers.TryGetValue(b.Id, out var mover) ? mover.Name : "Quelqu'un";
                    string dest = b.Ch;
                    // Hors du verrou : Join annonce et sauvegarde.
                    ThreadPool.QueueUserWorkItem(_ => { if (Join(dest) == null) Moved?.Invoke(who, Live(dest)?.Name ?? ""); });
                }
                return;
            }
            bool changed = false;
            if (!_peers.TryGetValue(b.Id, out var p))
            {
                p = new Peer { Id = b.Id, Stream = new PeerStream(Settings.JitterBaseMs) };
                string key = b.Id.ToString();
                if (Settings.PeerVolumes.TryGetValue(key, out var v)) p.Volume = (float)v;
                p.LocalMute = Settings.PeerMutes.Contains(key);
                _peers[b.Id] = p;
                changed = true;
            }
            var ep = new IPEndPoint(addr, b.Port);
            // On garde la même adresse tant qu'elle reste valide (évite d'osciller entre loopback et IP LAN).
            if (!p.Endpoint.Equals(ep))
            {
                if (p.Endpoint.Port == 0 || now - p.AddressSeenTicks > Stopwatch.Frequency * 3)
                {
                    p.Endpoint = ep;
                    p.Address = ep.Serialize();
                    p.AddressSeenTicks = now;
                }
            }
            else p.AddressSeenTicks = now;

            // Les 1.0 / 1.1 annoncent le nom du salon, les 1.2+ son identifiant.
            string? ch = b.Rooms != null ? b.Ch : b.Ch == null ? null : Settings.VoiceChannels.FirstOrDefault(c => !c.Deleted && c.Name == b.Ch)?.Id ?? "legacy:" + b.Ch;
            if (p.Channel != ch) { p.Stream.Reset(); changed = true; }
            string? team = Teams.Get(b.Team)?.Id;
            if (p.Team != team) { p.Team = team; changed = true; }
            p.Name = b.Name; p.Color = b.Color; p.Channel = ch;
            p.Muted = b.Mute; p.Deafened = b.Deaf; p.TxMs = b.TxMs; p.Codec = b.Codec; p.Ns = b.Ns;
            p.LastSeenTicks = now;

            if (b.Rooms != null && MergeChannels(b.Rooms)) changed = true;
            if (changed) Publish();
        }
        // Notre salon vient d'être supprimé par quelqu'un : retour dans Général.
        if (Channel != null && Live(Channel) == null) ThreadPool.QueueUserWorkItem(_ => Join(ChannelBook.GeneralId));
    }

    // ------------------------------------------------------------------ Salons répliqués

    /// <summary>Fusionne la liste reçue d'un pair (appelé sous _lock). Renvoie true si quelque chose a changé.</summary>
    private bool MergeChannels(List<VoiceChannel> incoming)
    {
        bool changed = false;
        var list = Settings.VoiceChannels;
        foreach (var c in incoming)
        {
            if (c == null || !c.IsValid()) continue;
            var local = list.FirstOrDefault(x => x.Id == c.Id);
            if (local == null)
            {
                if (!c.Deleted && list.Count(x => !x.Deleted) >= ChannelBook.MaxLive + 20) continue;
                list.Add(c.Clone());
                changed = true;
            }
            else if (c.NewerThan(local))
            {
                list[list.IndexOf(local)] = c.Clone();
                changed = true;
            }
            _maxVersion = Math.Max(_maxVersion, c.V);
        }
        if (changed)
        {
            PruneTombstones();
            Settings.Save();
        }
        return changed;
    }

    private void PruneTombstones()
    {
        var dead = Settings.VoiceChannels.Where(c => c.Deleted).OrderBy(c => c.V).ToList();
        for (int i = 0; i < dead.Count - ChannelBook.MaxTombstones; i++) Settings.VoiceChannels.Remove(dead[i]);
    }

    private VoiceChannel? Live(string? id)
    {
        if (id == null) return null;
        lock (_lock) return Settings.VoiceChannels.FirstOrDefault(c => c.Id == id && !c.Deleted);
    }

    private List<VoiceChannel> LiveChannels()
    {
        lock (_lock) return Settings.VoiceChannels.Where(c => !c.Deleted).OrderBy(c => c.Order).ThenBy(c => c.Id, StringComparer.Ordinal).Select(c => c.Clone()).ToList();
    }

    /// <summary>Applique une modification locale à un salon avec une version plus récente que tout ce qu'on a vu.</summary>
    private string? EditChannel(string id, Action<VoiceChannel> change)
    {
        lock (_lock)
        {
            var c = Settings.VoiceChannels.FirstOrDefault(x => x.Id == id && !x.Deleted);
            if (c == null) return "Ce salon n'existe plus.";
            var n = c.Clone();
            change(n);
            n.V = NextVersion();
            n.By = Settings.UserId;
            Settings.VoiceChannels[Settings.VoiceChannels.IndexOf(c)] = n;
            PruneTombstones();
            Settings.Save();
        }
        Announce();
        return null;
    }

    private long NextVersion()
    {
        _maxVersion = Math.Max(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), _maxVersion + 1);
        return _maxVersion;
    }

    private static string? CleanName(string? name)
    {
        name = name?.Trim();
        return string.IsNullOrEmpty(name) ? null : name.Length > 40 ? name[..40] : name;
    }

    public string? CreateChannel(string name)
    {
        var n = CleanName(name);
        if (n == null) return "Nom de salon vide.";
        lock (_lock)
        {
            if (Settings.VoiceChannels.Count(c => !c.Deleted) >= ChannelBook.MaxLive) return $"Maximum {ChannelBook.MaxLive} salons.";
            long v = NextVersion();
            Settings.VoiceChannels.Add(new VoiceChannel { Id = "c-" + Guid.NewGuid().ToString("N")[..10], Name = n, Order = v, V = v, By = Settings.UserId });
            Settings.Save();
        }
        Announce();
        return null;
    }

    public string? RenameChannel(string id, string name)
    {
        var n = CleanName(name);
        return n == null ? "Nom de salon vide." : EditChannel(id, c => c.Name = n);
    }

    public string? DeleteChannel(string id)
    {
        if (id == ChannelBook.GeneralId) return "Le salon Général ne peut pas être supprimé.";
        var err = EditChannel(id, c => { c.Deleted = true; c.LockTeam = null; });
        if (err == null && Channel == id) Join(ChannelBook.GeneralId);
        return err;
    }

    public string? SetChannelLock(string id, bool locked)
    {
        if (locked && id == ChannelBook.GeneralId) return "Le salon Général reste ouvert à tous.";
        if (locked && Teams.Get(Settings.Team) == null) return "Choisis d'abord ton équipe (Paramètres > Mon profil).";
        return EditChannel(id, c => c.LockTeam = locked ? Settings.Team : null);
    }

    /// <summary>Déplace un joueur (glisser-déposer). Le PC du joueur applique lui-même le déplacement et le verrou.</summary>
    public string? MoveUser(uint userId, string channelId)
    {
        var c = Live(channelId);
        if (c == null) return "Ce salon n'existe plus.";
        if (userId == Settings.UserId) return Join(channelId);
        var p = Find(userId);
        if (p == null) return "Joueur introuvable.";
        if (c.LockTeam != null && c.LockTeam != p.Team) return $"{c.Name} est réservé à l'équipe {Teams.Get(c.LockTeam)!.Name}.";
        var b = new Beacon { T = "move", Id = Settings.UserId, Name = Settings.Name, Target = userId, Ch = channelId };
        for (int k = 0; k < 3; k++) _discovery?.Announce(b); // UDP : envoyé 3 fois, Join est idempotent
        return null;
    }

    private void Publish() => _snapshot = _peers.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    private void Tick()
    {
        long now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            var dead = _peers.Values.Where(p => now - p.LastSeenTicks > Stopwatch.Frequency * 4).Select(p => p.Id).ToList();
            foreach (var id in dead) _peers.Remove(id);
            if (dead.Count > 0) Publish();
        }
        Announce();
        // Pings
        Span<byte> ping = stackalloc byte[Proto.HeaderSize + 8];
        foreach (var p in _snapshot)
        {
            Proto.WriteHeader(ping, Proto.TypePing, Settings.UserId, 0);
            BitConverter.TryWriteBytes(ping[Proto.HeaderSize..], Stopwatch.GetTimestamp());
            _voice?.Send(ping, p.Address);
        }
    }

    private void Announce(string type = "hello")
    {
        _discovery?.Announce(new Beacon
        {
            T = type,
            Id = Settings.UserId,
            Name = Settings.Name,
            Color = Settings.Color,
            Port = _voice?.Port ?? 0,
            Ch = Channel,
            Mute = Settings.Muted,
            Deaf = Settings.Deafened,
            TxMs = Math.Round(TxLatencyMs, 2),
            Codec = Settings.Codec,
            Ns = Settings.NoiseSuppression,
            Team = Settings.Team,
            Rooms = AllChannelsCopy()
        });
    }

    private List<VoiceChannel> AllChannelsCopy()
    {
        lock (_lock) return Settings.VoiceChannels.Select(c => c.Clone()).ToList();
    }

    // ------------------------------------------------------------------ Commandes UI

    /// <summary>Rejoint un salon (null = quitter). Renvoie un message d'erreur, ou null si c'est fait.</summary>
    public string? Join(string? channel)
    {
        if (channel != null)
        {
            var c = Live(channel);
            if (c == null) return "Ce salon n'existe plus.";
            if (c.LockTeam != null && c.LockTeam != Settings.Team)
                return $"{c.Name} est réservé à l'équipe {Teams.Get(c.LockTeam)!.Name}.";
        }
        if (Channel == channel) return null;
        Channel = channel;
        foreach (var p in _snapshot) p.Stream.Reset();
        Settings.LastChannel = channel;
        Settings.Save();
        Announce();
        return null;
    }

    public void SetMuted(bool m) { Settings.Muted = m; if (!m && Settings.Deafened) Settings.Deafened = false; Settings.Save(); Announce(); }
    public void SetDeafened(bool d) { Settings.Deafened = d; Settings.Save(); Announce(); }


    public void SetPeerVolume(uint id, float v)
    {
        var p = Find(id); if (p == null) return;
        p.Volume = Math.Clamp(v, 0f, 2f);
        Settings.PeerVolumes[id.ToString()] = p.Volume;
        Settings.Save();
    }

    public void SetPeerMute(uint id, bool m)
    {
        var p = Find(id); if (p == null) return;
        p.LocalMute = m;
        if (m) Settings.PeerMutes.Add(id.ToString()); else Settings.PeerMutes.Remove(id.ToString());
        Settings.Save();
    }

    public void SetLoopback(bool on) { _selfStream.Reset(); Loopback = on; }

    public void SendChat(string text)
    {
        text = text.Trim();
        if (text.Length == 0) return;
        if (text.Length > 2000) text = text[..2000];
        var msg = new ChatMessage(Guid.NewGuid().ToString("N"), Settings.UserId, Settings.Name, Settings.Color, text, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        AddChat(msg);
        var json = JsonSerializer.SerializeToUtf8Bytes(msg);
        if (json.Length > 1400) return;
        var pkt = new byte[Proto.HeaderSize + json.Length];
        Proto.WriteHeader(pkt, Proto.TypeChat, Settings.UserId, 0);
        json.CopyTo(pkt, Proto.HeaderSize);
        // Envoyé 2 fois pour fiabiliser l'UDP (dédoublonné à la réception).
        for (int k = 0; k < 2; k++)
            foreach (var p in _snapshot) _voice?.Send(pkt, p.Address);
    }

    private void AddChat(ChatMessage m)
    {
        lock (_chat)
        {
            if (!_chatIds.Add(m.Id)) return;
            _chat.Add(m);
            if (_chat.Count > 500) _chat.RemoveAt(0);
        }
        ChatReceived?.Invoke(m);
    }

    public List<ChatMessage> ChatHistory() { lock (_chat) return _chat.ToList(); }

    /// <summary>Appliquer de nouveaux réglages ; redémarre l'audio si nécessaire.</summary>
    public void ApplySettings(Action<AppSettings> change)
    {
        var before = (Settings.InputDeviceId, Settings.OutputDeviceId, Settings.LowLatencyEngine, Settings.ExclusiveCapture, Settings.ExclusiveRender, Settings.Codec, Settings.NoiseSuppression, Settings.OpusBitrate, Settings.JitterBaseMs);
        change(Settings);
        if (!NoiseAvailable) Settings.NoiseSuppression = false;
        Settings.Save();
        var after = (Settings.InputDeviceId, Settings.OutputDeviceId, Settings.LowLatencyEngine, Settings.ExclusiveCapture, Settings.ExclusiveRender, Settings.Codec, Settings.NoiseSuppression, Settings.OpusBitrate, Settings.JitterBaseMs);
        if (before != after) StartAudio();
        Announce();
    }

    // ------------------------------------------------------------------ État pour l'UI

    public object Snapshot()
    {
        long now = Stopwatch.GetTimestamp();
        double rxSide = RenderQueueMs; // file de sortie maintenue côté carte son (période + marge)
        var peers = _snapshot.Select(p => new
        {
            id = p.Id,
            name = p.Name,
            color = p.Color,
            channel = p.Channel,
            team = p.Team,
            muted = p.Muted,
            deafened = p.Deafened,
            speaking = p.Channel == Channel && Channel != null && p.Stream.IsSpeaking(now),
            volume = p.Volume,
            localMute = p.LocalMute,
            rtt = Math.Round(p.RttMs, 2),
            codec = p.Codec,
            ns = p.Ns,
            txMs = p.TxMs,
            bufferMs = Math.Round(p.Stream.BufferMs, 2),
            latencyMs = p.RttMs < 0 ? -1 : Math.Round(p.TxMs + p.RttMs / 2 + p.Stream.BufferMs + rxSide, 1),
            underruns = p.Stream.Underruns,
            lost = p.Stream.Lost,
            late = p.Stream.Late
        }).ToArray();

        return new
        {
            self = new
            {
                id = Settings.UserId,
                name = Settings.Name,
                color = Settings.Color,
                team = Settings.Team,
                channel = Channel,
                muted = Settings.Muted,
                deafened = Settings.Deafened,
                speaking = SelfSpeaking,
                transmitting = Transmitting,
                inputDb = Math.Round(InputLevelDb, 1),
                loopback = Loopback,
                loopbackMs = Math.Round(TxLatencyMs + _selfStream.BufferMs + rxSide, 1),
                txMs = Math.Round(TxLatencyMs, 2),
                rxMs = Math.Round(rxSide, 2)
            },
            peers,
            channels = LiveChannels().Select(c => new { id = c.Id, name = c.Name, team = c.Team, lockTeam = c.LockTeam }),
            audio = new
            {
                error = AudioError,
                capture = CaptureInfo,
                render = RenderInfo,
                noiseAvailable = NoiseAvailable
            }
        };
    }

    public void Dispose()
    {
        try { Announce("bye"); } catch { }
        _timer?.Dispose();
        StopAudio();
        _ns?.Dispose();
        _discovery?.Dispose();
        _voice?.Dispose();
        NativeMethods.timeEndPeriod(1);
    }
}
