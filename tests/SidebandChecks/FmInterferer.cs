namespace SidebandChecks;

/// <summary>
/// A synthetic broadcast FM station, the kind that turns up on the adjacent channel during
/// tropo or E-skip: constant envelope, carrier at <c>offsetHz</c> from the recording's
/// centre, modulated by noise low-passed to 15 kHz with 25 kHz RMS deviation, clipped at
/// ±75 kHz. Deterministic for a given seed, so two runs see exactly the same interferer.
/// </summary>
internal sealed class FmInterferer
{
    internal static double RmsDeviationHz = 25_000; // 0 = plain carrier (diagnostics only)
    private const double PeakDeviationHz = 75_000;
    private const double AudioCutoffHz = 15_000;

    private readonly double _rate;
    private readonly double _carrierHz;
    private readonly double _amplitude;
    private readonly Random _random;
    private readonly double _pole;
    private readonly double _gain;
    private double _lp1, _lp2, _phase;

    public FmInterferer(double rate, double carrierHz, double amplitude, int seed)
    {
        _rate = rate;
        _carrierHz = carrierHz;
        _amplitude = amplitude;
        _pole = Math.Exp(-2 * Math.PI * AudioCutoffHz / rate);

        // Calibrate the noise-to-deviation gain on a throwaway generator with the same seed
        // family, so the deviation is right whatever the sample rate.
        var probe = new Random(seed ^ 0x5EED);
        double a = 0, b = 0, sum = 0;
        var n = (int)rate;
        for (var i = 0; i < n; i++)
        {
            a = _pole * a + (1 - _pole) * Gaussian(probe);
            b = _pole * b + (1 - _pole) * a;
            sum += b * b;
        }
        _gain = RmsDeviationHz / Math.Sqrt(sum / n);
        _random = new Random(seed);
    }

    /// <summary>Adds the interferer to interleaved I/Q floats in place.</summary>
    public void AddTo(Span<float> iq)
    {
        for (var i = 0; i + 1 < iq.Length; i += 2)
        {
            _lp1 = _pole * _lp1 + (1 - _pole) * Gaussian(_random);
            _lp2 = _pole * _lp2 + (1 - _pole) * _lp1;
            var deviation = Math.Clamp(_lp2 * _gain, -PeakDeviationHz, PeakDeviationHz);
            _phase += 2 * Math.PI * (_carrierHz + deviation) / _rate;
            if (_phase > Math.PI) _phase -= 2 * Math.PI;
            else if (_phase < -Math.PI) _phase += 2 * Math.PI;
            iq[i] += (float)(_amplitude * Math.Cos(_phase));
            iq[i + 1] += (float)(_amplitude * Math.Sin(_phase));
        }
    }

    private static double Gaussian(Random random)
    {
        var u1 = 1.0 - random.NextDouble();
        var u2 = random.NextDouble();
        return Math.Sqrt(-2 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}

/// <summary>Average power of a recording inside a frequency band, from a Hann-windowed FFT.</summary>
internal static class BandPower
{
    private const int Size = 8192;

    /// <summary>
    /// Power between <paramref name="lowHz"/> and <paramref name="highHz"/> (relative to the
    /// recording's centre) over the first <paramref name="seconds"/> seconds. A complex tone of
    /// amplitude A inside the band measures A².
    /// </summary>
    public static double Measure(string wavPath, double lowHz, double highHz, double seconds)
    {
        using var wav = new WavIq(wavPath);
        var window = new double[Size];
        double windowEnergy = 0;
        for (var i = 0; i < Size; i++)
        {
            window[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / Size);
            windowEnergy += window[i] * window[i];
        }

        var buffer = new float[Size * 2];
        var re = new double[Size];
        var im = new double[Size];
        var frames = (int)Math.Max(1, seconds * wav.Rate / Size);
        double total = 0;
        var used = 0;
        for (var f = 0; f < frames; f++)
        {
            if (wav.Read(buffer, Size) < Size) break;
            for (var i = 0; i < Size; i++)
            {
                re[i] = buffer[2 * i] * window[i];
                im[i] = buffer[2 * i + 1] * window[i];
            }
            Fft(re, im);
            for (var k = 0; k < Size; k++)
            {
                var hz = (k < Size / 2 ? k : k - Size) * (double)wav.Rate / Size;
                if (hz >= lowHz && hz <= highHz) total += re[k] * re[k] + im[k] * im[k];
            }
            used++;
        }
        return used == 0 ? 0 : total / (used * (double)Size * windowEnergy);
    }

    private static void Fft(double[] re, double[] im)
    {
        var n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            var bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (var len = 2; len <= n; len <<= 1)
        {
            var angle = -2 * Math.PI / len;
            var wr = Math.Cos(angle);
            var wi = Math.Sin(angle);
            for (var i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (var k = 0; k < len / 2; k++)
                {
                    var a = i + k;
                    var b = a + len / 2;
                    var tr = re[b] * cr - im[b] * ci;
                    var ti = re[b] * ci + im[b] * cr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                    var next = cr * wr - ci * wi;
                    ci = cr * wi + ci * wr;
                    cr = next;
                }
            }
        }
    }
}

/// <summary>Complex white Gaussian noise, deterministic for a given seed.</summary>
internal sealed class WhiteNoise(double sigmaPerComponent, int seed)
{
    private readonly Random _random = new(seed);

    public void AddTo(Span<float> iq)
    {
        for (var i = 0; i + 1 < iq.Length; i += 2)
        {
            var u1 = 1.0 - _random.NextDouble();
            var u2 = _random.NextDouble();
            var r = Math.Sqrt(-2 * Math.Log(u1)) * sigmaPerComponent;
            iq[i] += (float)(r * Math.Cos(2 * Math.PI * u2));
            iq[i + 1] += (float)(r * Math.Sin(2 * Math.PI * u2));
        }
    }
}
