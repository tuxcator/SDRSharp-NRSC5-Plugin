namespace SidebandChecks;

/// <summary>
/// The other way to drop a sideband: remove it from the IQ before libnrsc5 sees it, as SDRust
/// does (crates/sdrust-hd/src/engine.rs, SidebandFilter). Complex band-pass over 99-203 kHz on
/// one side of the carrier (RF terms: upper = above), a 191-tap Blackman-Harris windowed sinc
/// of half-width 52 kHz shifted to the band's centre. Runs on the 744187.5 S/s stream after the
/// resampler, so the stock libnrsc5 can be compared with the patched one on the same input.
/// </summary>
internal sealed class SidebandKeepFilter
{
    private const double InnerHz = 99_000;
    private const double OuterHz = 203_000;
    private const int Taps = 191;

    private readonly float[] _re;
    private readonly float[] _im;
    private readonly float[] _histRe = new float[2 * Taps];
    private readonly float[] _histIm = new float[2 * Taps];
    private int _pos;

    public SidebandKeepFilter(double rate, bool upper)
    {
        var centre = (InnerHz + OuterHz) / 2 * (upper ? 1 : -1);
        var fc = (OuterHz - InnerHz) / 2 / rate;
        var mid = (Taps - 1) / 2.0;
        var lowpass = new double[Taps];
        double sum = 0;
        for (var i = 0; i < Taps; i++)
        {
            var n = i - mid;
            var x = 2 * fc * n;
            var sinc = Math.Abs(x) < 1e-12 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            var w = 2 * Math.PI * i / (Taps - 1);
            var window = 0.35875 - 0.48829 * Math.Cos(w) + 0.14128 * Math.Cos(2 * w) - 0.01168 * Math.Cos(3 * w);
            lowpass[i] = 2 * fc * sinc * window;
            sum += lowpass[i];
        }

        // y[t] = sum_k h[k] e^{j w k} x[t-k]; stored reversed so the dot product runs oldest-first.
        _re = new float[Taps];
        _im = new float[Taps];
        for (var k = 0; k < Taps; k++)
        {
            var phase = 2 * Math.PI * centre / rate * k;
            _re[Taps - 1 - k] = (float)(lowpass[k] / sum * Math.Cos(phase));
            _im[Taps - 1 - k] = (float)(lowpass[k] / sum * Math.Sin(phase));
        }
    }

    /// <summary>Filters interleaved I/Q floats in place.</summary>
    public void Process(Span<float> iq)
    {
        for (var i = 0; i + 1 < iq.Length; i += 2)
        {
            _histRe[_pos] = _histRe[_pos + Taps] = iq[i];
            _histIm[_pos] = _histIm[_pos + Taps] = iq[i + 1];
            _pos = (_pos + 1) % Taps;
            float yr = 0, yi = 0;
            for (var j = 0; j < Taps; j++)
            {
                float xr = _histRe[_pos + j], xi = _histIm[_pos + j];
                yr += _re[j] * xr - _im[j] * xi;
                yi += _re[j] * xi + _im[j] * xr;
            }
            iq[i] = yr;
            iq[i + 1] = yi;
        }
    }
}
