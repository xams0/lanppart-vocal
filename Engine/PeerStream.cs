using System.Diagnostics;
using Concentus;
using LanppartVocal.Net;

namespace LanppartVocal.Engine;

/// <summary>
/// Tampon de réception (jitter buffer) d'un pair, en échantillons mono 48 kHz.
///
/// Objectif : garder le moins d'audio possible en attente. La marge démarre à
/// la valeur du profil (1 ms par défaut) et n'augmente que si un vrai trou de
/// gigue est détecté (pas en fin de phrase). Elle redescend toute seule après
/// quelques secondes sans incident. La dérive d'horloge entre les deux cartes
/// son est corrigée en retirant/ajoutant 1 échantillon par période (inaudible).
/// </summary>
public sealed class PeerStream
{
    private const int Capacity = 48000; // 1 s
    private const int MaxExtra = 48 * 60; // 60 ms max de marge adaptative
    private readonly float[] _ring = new float[Capacity];
    private int _read, _write, _count;
    private readonly object _lock = new();

    private bool _buffering = true;
    private bool _hasSeq;
    private uint _expectedSeq;
    private int _baseExtra;
    private int _extra;
    private long _lastUnderrunTicks;
    private bool _pendingUnderrun;
    private long _lastAdaptTicks;
    private IOpusDecoder? _opus;
    private readonly short[] _pcm = new short[2048];
    private readonly float[] _dec = new float[2048];
    private float _fadeIn;

    // Stats
    public long LastPacketTicks;
    public float Level;              // RMS lissé (0..1)
    public int Underruns;
    public int Lost;
    public int Late;
    public int Skips;
    public double AvgLevelSamples;   // remplissage moyen observé juste avant lecture
    public int LastReadSize = 128;

    public PeerStream(double baseExtraMs) => SetBase(baseExtraMs);

    public void SetBase(double baseExtraMs)
    {
        lock (_lock)
        {
            _baseExtra = Math.Clamp((int)(baseExtraMs * 48), 0, MaxExtra);
            _extra = _baseExtra;
        }
    }

    /// <summary>Attente moyenne d'un échantillon dans le tampon (ms).</summary>
    public double BufferMs => Math.Max(0, AvgLevelSamples - LastReadSize / 2.0) / 48.0;
    public double ExtraMs => _extra / 48.0;

    public bool IsSpeaking(long now) =>
        LastPacketTicks != 0 && (now - LastPacketTicks) < Stopwatch.Frequency / 6 && Level > 0.003f;

    public void Reset()
    {
        lock (_lock)
        {
            _read = _write = _count = 0;
            _buffering = true;
            _hasSeq = false;
            _extra = _baseExtra;
            _opus?.ResetState();
        }
    }

    /// <summary>Appelé par le thread réseau à chaque paquet voix.</summary>
    public void Push(in Proto.Header h)
    {
        long now = Stopwatch.GetTimestamp();
        int n;
        lock (_lock)
        {
            bool start = (h.Flags & Proto.FlagStart) != 0;
            if (_hasSeq && !start)
            {
                int diff = unchecked((int)(h.Seq - _expectedSeq));
                if (diff < 0) { if (diff > -64) { Late++; return; } }
                else if (diff > 0 && diff < 64)
                {
                    Lost += diff;
                    if (h.Codec == Proto.CodecOpus) ConcealOpus(Math.Min(diff, 4), h.Samples);
                }
            }
            _hasSeq = true;
            _expectedSeq = h.Seq + 1;

            // Un trou de lecture suivi rapidement d'un paquet = vraie gigue réseau → on élargit la marge.
            if (_pendingUnderrun)
            {
                _pendingUnderrun = false;
                if (!start && now - _lastUnderrunTicks < Stopwatch.Frequency / 40)
                {
                    _extra = Math.Min(MaxExtra, _extra + 48);
                    _lastAdaptTicks = now;
                }
            }

            n = Decode(h);
            if (n <= 0) return;
            if (start || _count == 0) _fadeIn = 0f;
            WriteRing(_dec.AsSpan(0, n));

            // Rattrapage brutal si on a accumulé trop de retard (ex : rafale après un pic réseau).
            int max = LastReadSize + _extra + 48 * 15;
            if (_count > max)
            {
                int drop = _count - (LastReadSize + _extra);
                _read = (_read + drop) % Capacity;
                _count -= drop;
                Skips++;
            }
        }

        float sum = 0;
        for (int i = 0; i < n; i++) sum += _dec[i] * _dec[i];
        float rms = MathF.Sqrt(sum / n);
        Level = Level * 0.7f + rms * 0.3f;
        LastPacketTicks = now;
    }

    private int Decode(in Proto.Header h)
    {
        int n = h.Samples;
        if (n <= 0 || n > _dec.Length) return 0;
        if (h.Codec == Proto.CodecPcm16)
        {
            var p = h.Payload;
            if (p.Length < n * 2) return 0;
            for (int i = 0; i < n; i++) _dec[i] = (short)(p[2 * i] | p[2 * i + 1] << 8) * (1f / 32768f);
            return n;
        }
        if (h.Codec == Proto.CodecOpus)
        {
            _opus ??= OpusCodecFactory.CreateDecoder(48000, 1);
            try
            {
                int got = _opus.Decode(h.Payload, _pcm.AsSpan(0, n), n, false);
                for (int i = 0; i < got; i++) _dec[i] = _pcm[i] * (1f / 32768f);
                return got;
            }
            catch { return 0; }
        }
        return 0;
    }

    private void ConcealOpus(int frames, int frameSize)
    {
        if (_opus == null || frameSize <= 0 || frameSize > _pcm.Length) return;
        for (int f = 0; f < frames; f++)
        {
            try
            {
                int got = _opus.Decode(ReadOnlySpan<byte>.Empty, _pcm.AsSpan(0, frameSize), frameSize, false);
                for (int i = 0; i < got; i++) _dec[i] = _pcm[i] * (1f / 32768f);
                WriteRing(_dec.AsSpan(0, got));
            }
            catch { return; }
        }
    }

    private void WriteRing(ReadOnlySpan<float> s)
    {
        int n = Math.Min(s.Length, Capacity - _count);
        for (int i = 0; i < n; i++)
        {
            _ring[_write] = s[i];
            _write = (_write + 1) % Capacity;
        }
        _count += n;
    }

    private float ReadOne()
    {
        float v = _ring[_read];
        _read = (_read + 1) % Capacity;
        _count--;
        return v;
    }

    /// <summary>Appelé par le thread de rendu : ajoute <paramref name="dst"/>.Length échantillons ×gain au mix.</summary>
    public void ReadAdd(Span<float> dst, float gain)
    {
        int n = dst.Length;
        long now = Stopwatch.GetTimestamp();
        lock (_lock)
        {
            LastReadSize = n;
            int target = n + _extra;
            if (_buffering)
            {
                if (_count < target) return;
                _buffering = false;
            }

            AvgLevelSamples = AvgLevelSamples * 0.95 + _count * 0.05;

            if (_count < n)
            {
                // Trou : on joue ce qu'on a avec un fondu, puis on se remet en attente.
                int have = _count;
                for (int i = 0; i < have; i++)
                {
                    float fade = 1f - (float)i / have;
                    dst[i] += ReadOne() * gain * fade * _fadeIn;
                }
                _buffering = true;
                Underruns++;
                _pendingUnderrun = true;
                _lastUnderrunTicks = now;
                return;
            }

            int surplus = _count - n;
            if (surplus > _extra + 48 && n > 32)
            {
                // Trop d'avance : on compresse n+1 échantillons dans n.
                Resample(dst, n + 1, gain);
            }
            else if (surplus < _extra / 2 && _count > n + 1 && n > 32)
            {
                // Pas assez d'avance : on étire n-1 échantillons sur n.
                Resample(dst, n - 1, gain);
            }
            else
            {
                for (int i = 0; i < n; i++) dst[i] += ReadOne() * gain * NextFade();
            }

            // Retour progressif vers la marge de base après 6 s sans incident.
            if (_extra > _baseExtra && now - _lastAdaptTicks > Stopwatch.Frequency * 6)
            {
                _extra = Math.Max(_baseExtra, _extra - 24);
                _lastAdaptTicks = now;
            }
        }
    }

    private float NextFade()
    {
        if (_fadeIn >= 1f) return 1f;
        _fadeIn = MathF.Min(1f, _fadeIn + 1f / 96f); // fondu d'entrée de 2 ms
        return _fadeIn;
    }

    private void Resample(Span<float> dst, int srcCount, float gain)
    {
        int n = dst.Length;
        Span<float> tmp = stackalloc float[srcCount];
        for (int i = 0; i < srcCount; i++) tmp[i] = ReadOne();
        double step = (double)(srcCount - 1) / (n - 1);
        for (int i = 0; i < n; i++)
        {
            double pos = i * step;
            int k = (int)pos;
            float f = (float)(pos - k);
            float a = tmp[k], b = k + 1 < srcCount ? tmp[k + 1] : a;
            dst[i] += (a + (b - a) * f) * gain * NextFade();
        }
    }
}
