using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SDRSharp.NRSC5;

// Copia literal del remuestreador de Dev 4.0.0, solo para pruebas: es la linea base con la
// que se mide la version actual en el mismo proceso. No forma parte del plugin.

/// <summary>
/// Arbitrary-ratio complex resampler built on a Kaiser-windowed sinc polyphase bank.
///
/// The previous implementation interpolated linearly, which has no usable stopband:
/// at the 768 kS/s of an Airspy HF+ the decimation ratio is only 1.03 and the damage
/// is small, but an RTL-SDR at 1.2 or 2.4 MS/s folds everything above 372 kHz straight
/// back onto the digital sidebands. The bank below places a real anti-alias filter in
/// front of the decimation, with the cutoff tracking whichever rate is lower.
///
/// Callers must mix the wanted carrier down to DC *before* resampling, otherwise the
/// filter removes the very signal being tuned.
/// </summary>
internal sealed class Resampler400
{
    private const int Phases = 512;
    private const double KaiserBeta = 8.6;

    // A fixed tap count would keep the transition band a constant fraction of the *input*
    // rate, so the faster the input the wider the skirt in Hz. At 2.4 MS/s a 24-tap design
    // only reaches -12 dB by 400 kHz, which lets an adjacent channel fold straight onto the
    // sidebands. Scaling the length with the decimation ratio keeps the skirt ~75 kHz wide
    // in absolute terms whatever the front end is running at.
    private const int MinTaps = 32;
    private const int MaxTaps = 160;

    private float[] _bank = Array.Empty<float>();
    private int _taps;
    private int _leftWing;
    private int _rightWing;
    private float[] _work = Array.Empty<float>();
    private int _workPairs;
    private double _inputRate;
    private double _outputRate;
    private double _step = 1;
    private double _position;
    private bool _primed;

    /// <summary>
    /// Rebuilds the filter bank when either rate changes. Rebuilding is deliberately
    /// tied to a rate change only: re-assigning the same rate must not disturb the
    /// running phase, or the decoder loses lock every time SDR# re-announces its rate.
    /// </summary>
    public void Configure(double inputRate, double outputRate)
    {
        if (inputRate <= 0 || outputRate <= 0) return;
        if (Math.Abs(inputRate - _inputRate) < 0.5 && Math.Abs(outputRate - _outputRate) < 0.5) return;

        _inputRate = inputRate;
        _outputRate = outputRate;
        _step = inputRate / outputRate;

        var ratio = Math.Max(1.0, inputRate / outputRate);
        _taps = Math.Clamp((int)Math.Ceiling(32 * ratio / 2) * 2, MinTaps, MaxTaps);
        _leftWing = _taps / 2 - 1;
        _rightWing = _taps / 2;
        if (_bank.Length < Phases * _taps) _bank = new float[Phases * _taps];

        BuildBank(Math.Min(1.0, outputRate / inputRate) * 0.45);
        Reset();
    }

    /// <summary>
    /// Clears the filter history. Called on retune: the samples still in the delay line
    /// belong to the previous signal and would smear across the first block of the new one.
    /// </summary>
    public void Reset()
    {
        _workPairs = 0;
        _position = 0;
        _primed = false;
    }

    /// <summary>
    /// Consumes <paramref name="complexCount"/> interleaved complex samples and appends
    /// the resampled result to <paramref name="output"/>, returning the number of complex
    /// samples produced. History is carried across calls so the stream stays continuous.
    /// </summary>
    public int Process(float[] input, int complexCount, ref float[] output)
    {
        if (complexCount <= 0 || _inputRate <= 0) return 0;

        Append(input, complexCount);

        // The first block has no past to filter against. Pre-load the window with the
        // leading sample so the very first outputs are not a fade-in from silence.
        if (!_primed)
        {
            _primed = true;
            _position = _leftWing;
        }

        var maxOut = (int)((_workPairs - _position - _rightWing) / _step) + 2;
        if (maxOut < 0) maxOut = 0;
        EnsureCapacity(ref output, maxOut * 2);

        // The per-sample state lives in locals for the length of the loop: fields written
        // inside it are stored back to memory on every iteration, locals stay in registers.
        var position = _position;
        var step = _step;
        var taps = _taps;
        var leftWing = _leftWing;
        var rightWing = _rightWing;
        var workPairs = _workPairs;
        var vectorised = Vector256.IsHardwareAccelerated;

        var produced = 0;
        while (true)
        {
            var baseIndex = (int)Math.Floor(position);
            if (baseIndex + rightWing >= workPairs) break;
            if (baseIndex < leftWing) { position = leftWing; continue; }

            var frac = position - baseIndex;
            var phase = (int)(frac * Phases);
            if (phase >= Phases) phase = Phases - 1;

            var coefficients = phase * taps;
            var start = (baseIndex - leftWing) * 2;
            float real = 0, imag = 0;
            var tap = 0;
            if (vectorised)
            {
                (real, imag) = DotVector(coefficients, start);
                tap = taps;
            }
            for (; tap < taps; tap++)
            {
                var h = _bank[coefficients + tap];
                real += h * _work[start + tap * 2];
                imag += h * _work[start + tap * 2 + 1];
            }

            if (produced * 2 + 1 >= output.Length) EnsureCapacity(ref output, (produced + 1) * 2);
            output[produced * 2] = real;
            output[produced * 2 + 1] = imag;
            produced++;
            position += step;
        }
        _position = position;

        Consume();
        return produced;
    }

    /// <summary>
    /// One output sample: the dot product of the phase's taps with the input window.
    ///
    /// This is bound by memory, not arithmetic. Consecutive outputs land on unrelated
    /// phases of a 512-phase bank, so every sample pulls a fresh row of coefficients from
    /// L2. Dev 3.3.5 stored each coefficient twice, pre-paired for I and Q, which doubled
    /// the bytes behind every sample: 164 KB of bank at 40 taps, 655 KB at 160. Here each
    /// coefficient is stored once and spread across its I/Q pair in registers with one
    /// permute per four taps, which is cheaper than the cache lines it saves. That is what
    /// makes the difference at 2.4 MS/s and above, where the bank is largest.
    ///
    /// The rest matters at 32 to 40 taps, where setup and the final sum cost as much as
    /// the multiplications: two accumulators so the adds do not wait on each other, fused
    /// multiply-add where the CPU has it, and the eight lanes folded to one I/Q pair with
    /// two adds and a shuffle instead of eight lane extracts and seven scalar adds.
    ///
    /// Tap counts are always even, so what is left after the eight-tap steps is always a
    /// whole number of two-tap pairs.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private (float Real, float Imag) DotVector(int coefficients, int start)
    {
        ref var bank = ref MemoryMarshal.GetArrayDataReference(_bank);
        ref var work = ref MemoryMarshal.GetArrayDataReference(_work);
        var bankOffset = (nuint)coefficients;
        var workOffset = (nuint)start;
        var taps = _taps;

        var lowPairs = Vector256.Create(0, 0, 1, 1, 2, 2, 3, 3);
        var highPairs = Vector256.Create(4, 4, 5, 5, 6, 6, 7, 7);
        var sum0 = Vector256<float>.Zero;
        var sum1 = Vector256<float>.Zero;
        var tap = 0;
        for (; tap <= taps - 8; tap += 8)
        {
            var h = Vector256.LoadUnsafe(ref bank, bankOffset + (nuint)tap);
            var offset = (nuint)(tap * 2);
            sum0 = MultiplyAdd(Vector256.Shuffle(h, lowPairs), Vector256.LoadUnsafe(ref work, workOffset + offset), sum0);
            sum1 = MultiplyAdd(Vector256.Shuffle(h, highPairs), Vector256.LoadUnsafe(ref work, workOffset + offset + 8), sum1);
        }

        // r,i,r,i,r,i,r,i -> r,i,r,i
        var sum = sum0 + sum1;
        var half = sum.GetLower() + sum.GetUpper();
        for (; tap < taps; tap += 2)
        {
            var h0 = Unsafe.Add(ref bank, bankOffset + (nuint)tap);
            var h1 = Unsafe.Add(ref bank, bankOffset + (nuint)tap + 1);
            half = MultiplyAdd(Vector128.Create(h0, h0, h1, h1),
                Vector128.LoadUnsafe(ref work, workOffset + (nuint)(tap * 2)), half);
        }
        // r,i,r,i -> (r+r),(i+i)
        var pair = half + Vector128.Shuffle(half, Vector128.Create(2, 3, 0, 1));
        return (pair.ToScalar(), pair.GetElement(1));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<float> MultiplyAdd(Vector256<float> a, Vector256<float> b, Vector256<float> c) =>
        Fma.IsSupported ? Fma.MultiplyAdd(a, b, c) : a * b + c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> MultiplyAdd(Vector128<float> a, Vector128<float> b, Vector128<float> c) =>
        Fma.IsSupported ? Fma.MultiplyAdd(a, b, c) : a * b + c;

    private void Append(float[] input, int complexCount)
    {
        var required = (_workPairs + complexCount) * 2;
        if (_work.Length < required) Array.Resize(ref _work, Math.Max(required, _work.Length * 2));
        Array.Copy(input, 0, _work, _workPairs * 2, complexCount * 2);
        _workPairs += complexCount;
    }

    /// <summary>Drops the input samples no future output can reach, keeping the filter window.</summary>
    private void Consume()
    {
        var keepFrom = (int)Math.Floor(_position) - _leftWing;
        if (keepFrom <= 0) return;
        if (keepFrom > _workPairs) keepFrom = _workPairs;

        var remaining = _workPairs - keepFrom;
        if (remaining > 0) Array.Copy(_work, keepFrom * 2, _work, 0, remaining * 2);
        _workPairs = remaining;
        _position -= keepFrom;
    }

    private static void EnsureCapacity(ref float[] buffer, int length)
    {
        if (buffer.Length < length) Array.Resize(ref buffer, Math.Max(length, buffer.Length * 2));
    }

    /// <summary>
    /// Builds <see cref="Phases"/> fractionally-delayed copies of the same windowed sinc.
    /// Each phase is normalised to unity DC gain so the output level does not depend on
    /// where a sample happens to land between two input samples.
    /// </summary>
    private void BuildBank(double normalisedCutoff)
    {
        var i0Beta = BesselI0(KaiserBeta);
        var halfWidth = _taps / 2.0;

        for (var phase = 0; phase < Phases; phase++)
        {
            var frac = (double)phase / Phases;
            var offset = phase * _taps;
            double sum = 0;

            for (var tap = 0; tap < _taps; tap++)
            {
                var t = tap - _leftWing - frac;
                var sinc = 2 * normalisedCutoff * Sinc(2 * normalisedCutoff * t);

                var ratio = t / halfWidth;
                if (ratio < -1) ratio = -1;
                else if (ratio > 1) ratio = 1;
                var window = BesselI0(KaiserBeta * Math.Sqrt(1 - ratio * ratio)) / i0Beta;

                var value = sinc * window;
                _bank[offset + tap] = (float)value;
                sum += value;
            }

            if (Math.Abs(sum) < 1e-12) continue;
            var gain = (float)(1.0 / sum);
            for (var tap = 0; tap < _taps; tap++) _bank[offset + tap] *= gain;
        }
    }

    /// <summary>
    /// The ideal low-pass impulse response the window is applied to.
    /// </summary>
    private static double Sinc(double x) =>
        Math.Abs(x) < 1e-9 ? 1.0 : Math.Sin(Math.PI * x) / (Math.PI * x);

    /// <summary>
    /// Modified Bessel function of the first kind, order zero: the Kaiser window is defined
    /// in terms of it. Evaluated by its series, which converges quickly for the range used here.
    /// </summary>
    private static double BesselI0(double x)
    {
        double sum = 1, term = 1;
        var halfSquared = x * x / 4;
        for (var k = 1; k < 40; k++)
        {
            term *= halfSquared / (k * (double)k);
            sum += term;
            if (term < sum * 1e-16) break;
        }
        return sum;
    }
}
