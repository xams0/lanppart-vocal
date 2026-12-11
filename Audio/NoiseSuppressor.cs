using System.Runtime.InteropServices;

namespace LanppartVocal.Audio;

/// <summary>
/// Réduction de bruit par réseau de neurones (RNNoise, Xiph, open source).
/// Travaille par trames fixes de 480 échantillons (10 ms à 48 kHz) : c'est elle qui
/// coûte ~10 ms de latence quand on l'active. Renvoie aussi une probabilité de voix.
/// </summary>
public sealed unsafe class NoiseSuppressor : IDisposable
{
    public const int FrameSize = 480;

    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr rnnoise_create(IntPtr model);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)] private static extern void rnnoise_destroy(IntPtr st);
    [DllImport("rnnoise", CallingConvention = CallingConvention.Cdecl)] private static extern float rnnoise_process_frame(IntPtr st, float* output, float* input);

    private IntPtr _state;
    private readonly float[] _in = new float[FrameSize];
    private readonly float[] _out = new float[FrameSize];
    private int _fill;

    public float VoiceProbability { get; private set; }

    public static bool IsAvailable()
    {
        try
        {
            var s = rnnoise_create(IntPtr.Zero);
            if (s == IntPtr.Zero) return false;
            rnnoise_destroy(s);
            return true;
        }
        catch { return false; }
    }

    public NoiseSuppressor()
    {
        _state = rnnoise_create(IntPtr.Zero);
        if (_state == IntPtr.Zero) throw new InvalidOperationException("RNNoise indisponible.");
    }

    /// <summary>
    /// Pousse des échantillons ; écrit dans <paramref name="output"/> les trames traitées
    /// disponibles et renvoie leur nombre (multiple de 480, ou 0).
    /// </summary>
    public int Process(ReadOnlySpan<float> input, Span<float> output)
    {
        int written = 0;
        foreach (var s in input)
        {
            _in[_fill++] = s * 32768f; // RNNoise attend l'échelle int16
            if (_fill == FrameSize)
            {
                fixed (float* pi = _in, po = _out)
                    VoiceProbability = rnnoise_process_frame(_state, po, pi);
                _fill = 0;
                if (written + FrameSize <= output.Length)
                {
                    for (int i = 0; i < FrameSize; i++) output[written + i] = _out[i] * (1f / 32768f);
                    written += FrameSize;
                }
            }
        }
        return written;
    }

    public void Dispose()
    {
        if (_state != IntPtr.Zero) { rnnoise_destroy(_state); _state = IntPtr.Zero; }
    }
}
