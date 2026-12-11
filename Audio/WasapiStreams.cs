using System.Runtime.InteropServices;

namespace LanppartVocal.Audio;

public sealed record AudioDeviceInfo(string Id, string Name, bool IsDefault);

public static class AudioDevices
{
    public static List<AudioDeviceInfo> List(bool capture)
    {
        var result = new List<AudioDeviceInfo>();
        var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
        try
        {
            var flow = capture ? EDataFlow.Capture : EDataFlow.Render;
            string? defId = null;
            if (en.GetDefaultAudioEndpoint(flow, ERole.Console, out var def) == 0)
            {
                def.GetId(out defId);
                Marshal.ReleaseComObject(def);
            }
            if (en.EnumAudioEndpoints(flow, AudClnt.DeviceStateActive, out var col) != 0) return result;
            col.GetCount(out uint n);
            for (uint i = 0; i < n; i++)
            {
                if (col.Item(i, out var dev) != 0) continue;
                dev.GetId(out var id);
                result.Add(new AudioDeviceInfo(id, FriendlyName(dev) ?? id, id == defId));
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(col);
        }
        finally { Marshal.ReleaseComObject(en); }
        return result;
    }

    internal static string? FriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(0, out var store) != 0) return null;
        try
        {
            var key = NativeMethods.PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var pv) != 0) return null;
            string? s = pv.vt == 31 ? Marshal.PtrToStringUni(pv.p1) : null;
            NativeMethods.PropVariantClear(ref pv);
            return s;
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    internal static IMMDevice Open(IMMDeviceEnumerator en, bool capture, string? id)
    {
        var flow = capture ? EDataFlow.Capture : EDataFlow.Render;
        if (!string.IsNullOrEmpty(id) && en.GetDevice(id, out var dev) == 0)
        {
            if (dev.GetState(out uint st) == 0 && st == AudClnt.DeviceStateActive) return dev;
            Marshal.ReleaseComObject(dev);
        }
        int hr = en.GetDefaultAudioEndpoint(flow, ERole.Console, out var d);
        if (hr != 0) throw new InvalidOperationException(capture ? "Aucun micro trouvé." : "Aucune sortie audio trouvée.");
        return d;
    }
}

/// <summary>Informations exposées sur un flux ouvert (pour les stats / l'UI).</summary>
public sealed class StreamInfo
{
    public string DeviceName { get; init; } = "";
    public int SampleRate { get; init; }
    public int Channels { get; init; }
    public int PeriodFrames { get; init; }
    public int BufferFrames { get; init; }
    public bool LowLatencyEngine { get; init; }
    public bool Exclusive { get; init; }
    public double PeriodMs => PeriodFrames * 1000.0 / SampleRate;
    public double BufferMs => BufferFrames * 1000.0 / SampleRate;
    public string Format { get; init; } = "";
}

/// <summary>
/// Base commune capture / rendu WASAPI en mode partagé piloté par événement.
/// Essaie d'abord IAudioClient3 avec la plus petite période supportée par le moteur
/// audio Windows (souvent 128 trames = 2,67 ms à 48 kHz), sinon retombe sur le mode
/// partagé classique (~10 ms).
/// </summary>
public abstract class WasapiStreamBase : IDisposable
{
    protected const int InternalRate = 48000;
    private readonly bool _capture;
    private readonly string? _deviceId;
    private readonly bool _preferLowLatency;
    private Thread? _thread;
    private volatile bool _running;
    private Exception? _initError;
    private readonly ManualResetEventSlim _initDone = new(false);

    private protected IAudioClient? Client;
    private protected WaveFormatInfo Fmt = null!;
    protected int BufferFrames;
    protected int PeriodFrames;
    private EventWaitHandle? _event;

    public StreamInfo? Info { get; private set; }
    public event Action<string>? Faulted;

    private readonly bool _exclusive;
    /// <summary>Vrai si le périphérique a été ouvert en mode exclusif (accès direct, latence minimale).</summary>
    public bool Exclusive { get; private set; }

    protected WasapiStreamBase(bool capture, string? deviceId, bool preferLowLatency, bool exclusive)
    {
        _capture = capture;
        _deviceId = deviceId;
        _preferLowLatency = preferLowLatency;
        _exclusive = exclusive;
    }

    private const int AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED = unchecked((int)0x88890019);

    /// <summary>
    /// Mode exclusif : on contourne le mixeur de Windows. Essaie plusieurs formats
    /// (48 kHz de préférence) et la plus petite période acceptée par le pilote.
    /// </summary>
    private bool TryInitExclusive(IMMDevice dev, ref object obj)
    {
        var iid = AudClnt.IID_IAudioClient;
        int mixCh = Fmt.Channels;
        var rates = new[] { 48000, Fmt.SampleRate }.Distinct();
        var chans = new[] { mixCh, 1, 2 }.Distinct();
        var formats = new (int bits, int valid, bool isFloat)[] { (32, 32, true), (16, 16, false), (32, 24, false), (24, 24, false), (32, 32, false) };
        foreach (int rate in rates)
        foreach (int ch in chans)
        foreach (var f in formats)
        {
            IntPtr wfx = BuildFormat(rate, ch, f.bits, f.valid, f.isFloat);
            try
            {
                if (Client!.IsFormatSupported(AudClnt.ShareModeExclusive, wfx, out _) != 0) continue;
                Client.GetDevicePeriod(out _, out long minPeriod);
                int hr = Client.Initialize(AudClnt.ShareModeExclusive, AudClnt.StreamFlagsEventCallback, minPeriod, minPeriod, wfx, IntPtr.Zero);
                if (hr == AUDCLNT_E_BUFFER_SIZE_NOT_ALIGNED)
                {
                    Client.GetBufferSize(out uint frames);
                    long aligned = (long)(10_000_000.0 * frames / rate + 0.5);
                    Marshal.ReleaseComObject(Client);
                    if (dev.Activate(ref iid, AudClnt.ClsCtxAll, IntPtr.Zero, out obj) != 0) return false;
                    Client = (IAudioClient)obj;
                    hr = Client.Initialize(AudClnt.ShareModeExclusive, AudClnt.StreamFlagsEventCallback, aligned, aligned, wfx, IntPtr.Zero);
                }
                if (hr == 0)
                {
                    Fmt = new WaveFormatInfo(rate, ch, f.bits, f.valid, f.isFloat, ch * f.bits / 8);
                    Client.GetBufferSize(out uint bf);
                    PeriodFrames = (int)bf;
                    return true;
                }
                // Échec (périphérique occupé par une autre app en exclusif, etc.) : client à recréer.
                Marshal.ReleaseComObject(Client);
                if (dev.Activate(ref iid, AudClnt.ClsCtxAll, IntPtr.Zero, out obj) != 0) return false;
                Client = (IAudioClient)obj;
            }
            finally { Marshal.FreeHGlobal(wfx); }
        }
        return false;
    }

    private static IntPtr BuildFormat(int rate, int ch, int bits, int valid, bool isFloat)
    {
        IntPtr p = Marshal.AllocHGlobal(40);
        int block = ch * bits / 8;
        Marshal.WriteInt16(p, 0, unchecked((short)0xFFFE));
        Marshal.WriteInt16(p, 2, (short)ch);
        Marshal.WriteInt32(p, 4, rate);
        Marshal.WriteInt32(p, 8, rate * block);
        Marshal.WriteInt16(p, 12, (short)block);
        Marshal.WriteInt16(p, 14, (short)bits);
        Marshal.WriteInt16(p, 16, 22);
        Marshal.WriteInt16(p, 18, (short)valid);
        Marshal.WriteInt32(p, 20, ch == 1 ? 0x4 : ch == 2 ? 0x3 : 0); // SPEAKER_FRONT_CENTER / FL|FR
        var sub = isFloat ? new Guid("00000003-0000-0010-8000-00aa00389b71") : new Guid("00000001-0000-0010-8000-00aa00389b71");
        Marshal.StructureToPtr(sub, p + 24, false);
        return p;
    }

    public void Start()
    {
        _running = true;
        _thread = new Thread(ThreadMain)
        {
            IsBackground = true,
            Name = _capture ? "LV-Capture" : "LV-Render",
            Priority = ThreadPriority.Highest
        };
        _thread.SetApartmentState(ApartmentState.MTA);
        _thread.Start();
        _initDone.Wait();
        if (_initError != null) throw new InvalidOperationException(_initError.Message, _initError);
    }

    private void ThreadMain()
    {
        IMMDeviceEnumerator? en = null;
        IMMDevice? dev = null;
        IntPtr mm = IntPtr.Zero;
        try
        {
            en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            dev = AudioDevices.Open(en, _capture, _deviceId);
            string name = AudioDevices.FriendlyName(dev) ?? "?";
            var iid = AudClnt.IID_IAudioClient;
            Check(dev.Activate(ref iid, AudClnt.ClsCtxAll, IntPtr.Zero, out var obj), "Activate");
            Client = (IAudioClient)obj;
            Check(Client.GetMixFormat(out var mixPtr), "GetMixFormat");
            bool lowLat = false;
            try
            {
                Fmt = WaveFormatInfo.FromPointer(mixPtr);
                _event = new EventWaitHandle(false, EventResetMode.AutoReset);

                if (_exclusive)
                {
                    Exclusive = TryInitExclusive(dev, ref obj);
                    if (!Exclusive)
                    {
                        if (Client != null) Marshal.ReleaseComObject(Client);
                        Check(dev.Activate(ref iid, AudClnt.ClsCtxAll, IntPtr.Zero, out obj), "Activate");
                        Client = (IAudioClient)obj;
                    }
                    else lowLat = true;
                }

                if (!Exclusive && _preferLowLatency && obj is IAudioClient3 c3)
                {
                    if (c3.GetSharedModeEnginePeriod(mixPtr, out uint defP, out uint fundP, out uint minP, out _) == 0 && minP > 0 && minP < defP)
                    {
                        int hr3 = c3.InitializeSharedAudioStream(AudClnt.StreamFlagsEventCallback, minP, mixPtr, IntPtr.Zero);
                        if (hr3 == 0) { lowLat = true; PeriodFrames = (int)minP; }
                        else
                        {
                            // Le client est inutilisable après un échec d'init : on le recrée.
                            Marshal.ReleaseComObject(Client);
                            Check(dev.Activate(ref iid, AudClnt.ClsCtxAll, IntPtr.Zero, out obj), "Activate");
                            Client = (IAudioClient)obj;
                        }
                    }
                }
                if (!lowLat)
                {
                    Client!.GetDevicePeriod(out long defPeriod, out _);
                    Check(Client.Initialize(AudClnt.ShareModeShared, AudClnt.StreamFlagsEventCallback, 0, 0, mixPtr, IntPtr.Zero), "Initialize");
                    PeriodFrames = (int)Math.Round(defPeriod / 1e7 * Fmt.SampleRate);
                }
            }
            finally { NativeMethods.CoTaskMemFree(mixPtr); }

            Check(Client!.GetBufferSize(out uint bf), "GetBufferSize");
            BufferFrames = (int)bf;
            Check(Client.SetEventHandle(_event!.SafeWaitHandle.DangerousGetHandle()), "SetEventHandle");
            OnInitialized();
            Info = new StreamInfo
            {
                DeviceName = name,
                SampleRate = Fmt.SampleRate,
                Channels = Fmt.Channels,
                PeriodFrames = PeriodFrames,
                BufferFrames = BufferFrames,
                LowLatencyEngine = lowLat,
                Exclusive = Exclusive,
                Format = Fmt.ToString()
            };

            uint taskIndex = 0;
            mm = NativeMethods.AvSetMmThreadCharacteristicsW("Pro Audio", ref taskIndex);
            if (mm != IntPtr.Zero) NativeMethods.AvSetMmThreadPriority(mm, 2 /* AVRT_PRIORITY_HIGH */);

            PreStart();
            Check(Client.Start(), "Start");
        }
        catch (Exception ex)
        {
            _initError = ex;
            _initDone.Set();
            Cleanup(en, dev, mm);
            return;
        }
        _initDone.Set();

        try
        {
            while (_running)
            {
                if (!_event!.WaitOne(200)) continue;
                if (!_running) break;
                Process();
            }
        }
        catch (Exception ex)
        {
            if (_running) Faulted?.Invoke(ex.Message);
        }
        finally
        {
            try { Client?.Stop(); } catch { }
            Cleanup(en, dev, mm);
        }
    }

    private void Cleanup(IMMDeviceEnumerator? en, IMMDevice? dev, IntPtr mm)
    {
        if (mm != IntPtr.Zero) NativeMethods.AvRevertMmThreadCharacteristics(mm);
        ReleaseServices();
        if (Client != null) { try { Marshal.ReleaseComObject(Client); } catch { } Client = null; }
        if (dev != null) Marshal.ReleaseComObject(dev);
        if (en != null) Marshal.ReleaseComObject(en);
    }

    protected abstract void OnInitialized();
    protected virtual void PreStart() { }
    protected abstract void Process();
    protected abstract void ReleaseServices();

    protected static void Check(int hr, string what)
    {
        if (hr == 0) return;
        string msg = unchecked((uint)hr) switch
        {
            0x8889000A => "périphérique déjà utilisé en mode exclusif par une autre application",
            0x88890004 => "périphérique débranché ou désactivé",
            0x8889000E => "le mode exclusif est interdit dans les propriétés Windows de ce périphérique",
            0x80070005 => "accès refusé (vérifie les autorisations micro de Windows : Confidentialité > Microphone)",
            _ => $"WASAPI {what} a échoué"
        };
        throw new InvalidOperationException($"{msg} (0x{hr:X8}).");
    }

    public void Dispose()
    {
        _running = false;
        _event?.Set();
        _thread?.Join(1000);
        _event?.Dispose();
        GC.SuppressFinalize(this);
    }

    // --- Conversion de format ---

    protected unsafe float ReadSample(byte* p)
    {
        if (Fmt.IsFloat) return *(float*)p;
        return Fmt.BitsPerSample switch
        {
            16 => *(short*)p / 32768f,
            24 => ((p[0] << 8 | p[1] << 16 | p[2] << 24) >> 8) / 8388608f,
            32 => *(int*)p / 2147483648f,
            _ => 0f
        };
    }

    protected unsafe void WriteSample(byte* p, float v)
    {
        if (Fmt.IsFloat) { *(float*)p = v; return; }
        v = Math.Clamp(v, -1f, 1f);
        switch (Fmt.BitsPerSample)
        {
            case 16: *(short*)p = (short)(v * 32767f); break;
            case 24:
                int i24 = (int)(v * 8388607f);
                p[0] = (byte)i24; p[1] = (byte)(i24 >> 8); p[2] = (byte)(i24 >> 16);
                break;
            case 32: *(int*)p = (int)(v * 2147483647f); break;
        }
    }
}

/// <summary>Capture micro → mono float 48 kHz, livré au callback à chaque période.</summary>
public sealed class WasapiCapture : WasapiStreamBase
{
    private IAudioCaptureClient? _cap;
    private readonly Action<ReadOnlySpan<float>> _onSamples;
    private float[] _mono = new float[4096];
    private float[] _rs = new float[8192];
    private LinearResampler? _resampler;

    public WasapiCapture(string? deviceId, bool lowLatency, bool exclusive, Action<ReadOnlySpan<float>> onSamples)
        : base(true, deviceId, lowLatency, exclusive) => _onSamples = onSamples;

    protected override void OnInitialized()
    {
        var iid = AudClnt.IID_IAudioCaptureClient;
        Check(Client!.GetService(ref iid, out var svc), "GetService(capture)");
        _cap = (IAudioCaptureClient)svc;
        if (Fmt.SampleRate != InternalRate) _resampler = new LinearResampler(Fmt.SampleRate, InternalRate);
    }

    protected override unsafe void Process()
    {
        // En exclusif : un seul paquet par événement. En partagé : on vide la file.
        for (int guard = 0; guard < 64; guard++)
        {
            if (!Exclusive && (_cap!.GetNextPacketSize(out uint packet) != 0 || packet == 0)) return;
            if (_cap!.GetBuffer(out IntPtr data, out uint frames, out uint flags, out _, out _) != 0) return; // inclut AUDCLNT_S_BUFFER_EMPTY
            if (frames == 0) { _cap.ReleaseBuffer(0); return; }
            int n = (int)frames;
            if (_mono.Length < n) _mono = new float[n * 2];
            if ((flags & AudClnt.BufferFlagsSilent) != 0)
            {
                Array.Clear(_mono, 0, n);
            }
            else
            {
                byte* p = (byte*)data;
                int ch = Fmt.Channels, bps = Fmt.BlockAlign / ch;
                float inv = 1f / ch;
                for (int i = 0; i < n; i++)
                {
                    float s = 0;
                    for (int c = 0; c < ch; c++) s += ReadSample(p + (i * ch + c) * bps);
                    _mono[i] = s * inv;
                }
            }
            _cap.ReleaseBuffer(frames);

            if (_resampler == null)
            {
                _onSamples(new ReadOnlySpan<float>(_mono, 0, n));
            }
            else
            {
                int need = (int)((long)n * InternalRate / Fmt.SampleRate) + 16;
                if (_rs.Length < need) _rs = new float[need];
                int produced = _resampler.ProcessPush(new ReadOnlySpan<float>(_mono, 0, n), _rs);
                if (produced > 0) _onSamples(new ReadOnlySpan<float>(_rs, 0, produced));
            }
            if (Exclusive) return;
        }
    }

    protected override void ReleaseServices()
    {
        if (_cap != null) { try { Marshal.ReleaseComObject(_cap); } catch { } _cap = null; }
    }
}

/// <summary>
/// Rendu : à chaque période, demande au callback N échantillons mono float 48 kHz
/// et les écrit dans le tampon de la carte son. La file côté carte est volontairement
/// maintenue juste au-dessus d'une période (+1,5 ms de marge) pour minimiser la latence.
/// </summary>
public sealed class WasapiRender : WasapiStreamBase
{
    private IAudioRenderClient? _rc;
    private readonly Action<Span<float>> _fill;
    private float[] _mono = new float[8192];
    private float[] _src = new float[8192];
    private LinearResampler? _resampler;
    private int _targetQueue;

    public double QueueMs => _targetQueue * 1000.0 / Math.Max(1, Fmt?.SampleRate ?? 48000);

    public WasapiRender(string? deviceId, bool lowLatency, bool exclusive, Action<Span<float>> fill)
        : base(false, deviceId, lowLatency, exclusive) => _fill = fill;

    protected override void OnInitialized()
    {
        var iid = AudClnt.IID_IAudioRenderClient;
        Check(Client!.GetService(ref iid, out var svc), "GetService(render)");
        _rc = (IAudioRenderClient)svc;
        if (Fmt.SampleRate != InternalRate) _resampler = new LinearResampler(InternalRate, Fmt.SampleRate);
        int safety = (int)Math.Ceiling(Fmt.SampleRate * 0.0015);
        // En exclusif, le pilote alterne deux tampons d'une période : on remplit tout à chaque événement.
        _targetQueue = Exclusive ? BufferFrames : Math.Min(BufferFrames, PeriodFrames + safety);
    }

    protected override void PreStart()
    {
        // Pré-remplissage en silence pour démarrer sans craquement.
        if (_rc!.GetBuffer((uint)_targetQueue, out _) == 0) _rc.ReleaseBuffer((uint)_targetQueue, AudClnt.BufferFlagsSilent);
    }

    protected override unsafe void Process()
    {
        int frames;
        if (Exclusive) frames = BufferFrames;
        else
        {
            if (Client!.GetCurrentPadding(out uint pad) != 0) return;
            frames = Math.Min(BufferFrames - (int)pad, _targetQueue - (int)pad);
        }
        if (frames <= 0) return;
        if (_mono.Length < frames) _mono = new float[frames * 2];

        var mono = new Span<float>(_mono, 0, frames);
        if (_resampler == null)
        {
            _fill(mono);
        }
        else
        {
            int need = _resampler.InputNeeded(frames);
            if (_src.Length < need) _src = new float[need * 2];
            var src = new Span<float>(_src, 0, need);
            _fill(src);
            _resampler.ProcessPull(src, mono);
        }

        if (_rc!.GetBuffer((uint)frames, out IntPtr data) != 0) return;
        byte* p = (byte*)data;
        int ch = Fmt.Channels, bps = Fmt.BlockAlign / ch;
        for (int i = 0; i < frames; i++)
        {
            float v = mono[i];
            for (int c = 0; c < ch; c++) WriteSample(p + (i * ch + c) * bps, v);
        }
        _rc.ReleaseBuffer((uint)frames, 0);
    }

    protected override void ReleaseServices()
    {
        if (_rc != null) { try { Marshal.ReleaseComObject(_rc); } catch { } _rc = null; }
    }
}
