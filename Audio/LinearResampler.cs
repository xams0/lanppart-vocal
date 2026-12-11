namespace LanppartVocal.Audio;

/// <summary>
/// Rééchantillonneur linéaire en flux, sans latence ajoutée (pas de fenêtre de
/// filtre). Utilisé seulement si la carte son ne tourne pas à 48 kHz.
/// </summary>
public sealed class LinearResampler
{
    private readonly double _step; // échantillons d'entrée par échantillon de sortie
    private double _frac = 1.0;    // >= 1 : il faut consommer une entrée
    private float _prev, _cur;

    public LinearResampler(int inRate, int outRate) => _step = (double)inRate / outRate;

    /// <summary>Nombre exact d'échantillons d'entrée nécessaires pour produire <paramref name="outCount"/> sorties.</summary>
    public int InputNeeded(int outCount)
    {
        if (outCount <= 0) return 0;
        return (int)Math.Floor(_frac + (outCount - 1) * _step);
    }

    /// <summary>Mode "pull" : input.Length doit valoir InputNeeded(output.Length).</summary>
    public void ProcessPull(ReadOnlySpan<float> input, Span<float> output)
    {
        int k = 0;
        for (int j = 0; j < output.Length; j++)
        {
            while (_frac >= 1.0)
            {
                _prev = _cur;
                _cur = k < input.Length ? input[k] : _cur;
                k++;
                _frac -= 1.0;
            }
            output[j] = _prev + (_cur - _prev) * (float)_frac;
            _frac += _step;
        }
    }

    /// <summary>Mode "push" : consomme toute l'entrée, renvoie le nombre de sorties produites.</summary>
    public int ProcessPush(ReadOnlySpan<float> input, Span<float> output)
    {
        int k = 0, o = 0;
        while (o < output.Length)
        {
            while (_frac >= 1.0)
            {
                if (k >= input.Length) return o;
                _prev = _cur;
                _cur = input[k++];
                _frac -= 1.0;
            }
            output[o++] = _prev + (_cur - _prev) * (float)_frac;
            _frac += _step;
        }
        return o;
    }
}
