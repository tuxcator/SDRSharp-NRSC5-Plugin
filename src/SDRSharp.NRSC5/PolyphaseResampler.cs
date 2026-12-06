using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SDRSharp.NRSC5;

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
/// filter removes the very signal being tuned. The decoder thread does both in one pass:
/// <see cref="PrepareInput"/> hands out the end of the filter history, the mixer writes
/// into it, and <see cref="ProcessPrepared"/> filters what was written.
/// </summary>
internal sealed class PolyphaseResampler
{
    private const int Phases = 512;
    private const int PhaseBits = 9;
    private const double KaiserBeta = 8.6;

    // A fixed tap count would keep the transition band a constant fraction of the *input*
    // rate, so the faster the input the wider the skirt in Hz. At 2.4 MS/s a 24-tap design
    // only reaches -12 dB by 400 kHz, which lets an adjacent channel fold straight onto the
    // sidebands. Scaling the length with the decimation ratio keeps the skirt ~75 kHz wide
    // in absolute terms whatever the front end is running at.
    private const int MinTaps = 32;
    private const int MaxTaps = 160;

    // Each bank row is padded with zero taps to a whole number of eight-float vectors, so
    // the dot product never needs a scalar tail. The padding reads at most this many
    // samples past the newest one, which is why the history keeps that much spare room.
    private const int RowAlign = 8;

    private float[] _bank = Array.Empty<float>();
    private int _taps;
    private int _stride;
    private int _leftWing;
    private int _rightWing;
    // Filter history, one plane for I and one for Q.
    private float[] _real = Array.Empty<float>();
    private float[] _imag = Array.Empty<float>();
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
        _stride = (_taps + RowAlign - 1) & ~(RowAlign - 1);
        _leftWing = _taps / 2 - 1;
        _rightWing = _taps / 2;
        if (_bank.Length < Phases * _stride) _bank = new float[Phases * _stride];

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
        PrepareInput(complexCount, out var real, out var imag);
        IqMixer.Deinterleave(input.AsSpan(0, complexCount * 2), real, imag);
        return ProcessPrepared(complexCount, ref output);
    }

    /// <summary>
    /// Makes room for <paramref name="complexCount"/> new samples at the end of the filter
    /// history and returns it as an I plane and a Q plane for the caller to fill. Nothing is
    /// taken in until <see cref="ProcessPrepared"/>: a caller that fails half way through
    /// leaves the history as it was.
    /// </summary>
    public void PrepareInput(int complexCount, out Span<float> real, out Span<float> imag)
    {
        if (complexCount < 0) throw new ArgumentOutOfRangeException(nameof(complexCount));
        var required = _workPairs + complexCount + RowAlign;
        if (_real.Length < required)
        {
            var size = Math.Max(required, _real.Length * 2);
            Array.Resize(ref _real, size);
            Array.Resize(ref _imag, size);
        }
        real = _real.AsSpan(_workPairs, complexCount);
        imag = _imag.AsSpan(_workPairs, complexCount);
    }

    /// <summary>
    /// Takes in the <paramref name="complexCount"/> samples written through
    /// <see cref="PrepareInput"/> and appends the resampled result to
    /// <paramref name="output"/> as interleaved IQ, returning the number of complex samples
    /// produced.
    /// </summary>
    public int ProcessPrepared(int complexCount, ref float[] output)
    {
        if (complexCount <= 0 || _inputRate <= 0) return 0;
        if (_workPairs + complexCount + RowAlign > _real.Length)
            throw new InvalidOperationException("PrepareInput must reserve the samples first.");

        _workPairs += complexCount;
        // The zero taps that pad each row reach past the newest sample. Zero times a stale
        // sample is zero, but zero times a stale infinity is not: give them silence.
        _real.AsSpan(_workPairs, _stride - _taps).Clear();
        _imag.AsSpan(_workPairs, _stride - _taps).Clear();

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

        var produced = Avx2.IsSupported && Fma.IsSupported && Sse2.X64.IsSupported
            ? FilterVector(ref output)
            : FilterScalar(ref output);

        Consume();
        return produced;
    }

    /// <summary>
    /// The output loop, one dot product per output sample.
    ///
    /// Two things made the 4.0.0 loop cost about 150 instructions per output at 34 to 40
    /// taps, where the multiply-adds themselves are fewer than twenty:
    ///
    /// - The history was interleaved, so every eight taps needed two cross-lane permutes to
    ///   spread the coefficients over their I/Q pairs, plus a scalar tail for the last two
    ///   taps of a 34-tap row. With an I plane and a Q plane each eight taps are one
    ///   coefficient load and two fused multiply-adds against plain loads, and the zero
    ///   padding removes the tail.
    /// - Three double-to-int conversions per output (floor, the input index, the phase).
    ///   Since .NET 9 a cast saturates, and each cast is about ten instructions. Here
    ///   <c>position * 512</c> is converted once with a plain truncating instruction: the
    ///   product is exact and the position is never negative, so the integer part is the
    ///   input index and the low nine bits are the phase, bit for bit what Floor and the
    ///   fraction gave.
    ///
    /// The bank keeps each coefficient once, as 4.0.0 did: consecutive outputs land on
    /// unrelated phases, so its size is what sets the cache traffic.
    /// </summary>
    private int FilterVector(ref float[] output)
    {
        var position = _position;
        var step = _step;
        var stride = (nuint)_stride;
        var leftWing = _leftWing;
        var rightWing = _rightWing;
        var workPairs = _workPairs;
        ref var bank = ref MemoryMarshal.GetArrayDataReference(_bank);
        ref var real = ref MemoryMarshal.GetArrayDataReference(_real);
        ref var imag = ref MemoryMarshal.GetArrayDataReference(_imag);
        ref var destination = ref MemoryMarshal.GetArrayDataReference(output);
        var capacity = output.Length / 2;

        var produced = 0;
        while (true)
        {
            var scaled = Sse2.X64.ConvertToInt64WithTruncation(Vector128.CreateScalarUnsafe(position * Phases));
            var baseIndex = (int)(scaled >> PhaseBits);
            if (baseIndex + rightWing >= workPairs) break;
            if (baseIndex < leftWing) { position = leftWing; continue; }

            var row = (nuint)((int)scaled & (Phases - 1)) * stride;
            var start = (nuint)(baseIndex - leftWing);
            var sumReal = Vector256<float>.Zero;
            var sumImag = Vector256<float>.Zero;
            for (nuint tap = 0; tap < stride; tap += RowAlign)
            {
                var h = Vector256.LoadUnsafe(ref bank, row + tap);
                sumReal = Fma.MultiplyAdd(h, Vector256.LoadUnsafe(ref real, start + tap), sumReal);
                sumImag = Fma.MultiplyAdd(h, Vector256.LoadUnsafe(ref imag, start + tap), sumImag);
            }

            // r0+r1 r2+r3 i0+i1 i2+i3 | r4+r5 r6+r7 i4+i5 i6+i7
            var pairs = Avx.HorizontalAdd(sumReal, sumImag);
            // ra rb ia ib
            var quads = pairs.GetLower() + pairs.GetUpper();
            // r i r i: the low eight bytes are the output sample, stored in one go.
            var sample = Sse3.HorizontalAdd(quads, quads);

            if (produced >= capacity)
            {
                EnsureCapacity(ref output, (produced + 1) * 2);
                destination = ref MemoryMarshal.GetArrayDataReference(output);
                capacity = output.Length / 2;
            }
            Unsafe.WriteUnaligned(
                ref Unsafe.As<float, byte>(ref Unsafe.Add(ref destination, produced * 2)),
                sample.AsDouble().ToScalar());
            produced++;
            position += step;
        }
        _position = position;
        return produced;
    }

    /// <summary>
    /// The same loop without vector instructions, for processors without AVX2 and FMA and
    /// for the test run that disables hardware intrinsics.
    /// </summary>
    private int FilterScalar(ref float[] output)
    {
        var position = _position;
        var produced = 0;
        while (true)
        {
            var scaled = (long)(position * Phases);
            var baseIndex = (int)(scaled >> PhaseBits);
            if (baseIndex + _rightWing >= _workPairs) break;
            if (baseIndex < _leftWing) { position = _leftWing; continue; }

            var row = ((int)scaled & (Phases - 1)) * _stride;
            var start = baseIndex - _leftWing;
            float real = 0, imag = 0;
            for (var tap = 0; tap < _stride; tap++)
            {
                var h = _bank[row + tap];
                real += h * _real[start + tap];
                imag += h * _imag[start + tap];
            }

            if (produced * 2 + 1 >= output.Length) EnsureCapacity(ref output, (produced + 1) * 2);
            output[produced * 2] = real;
            output[produced * 2 + 1] = imag;
            produced++;
            position += _step;
        }
        _position = position;
        return produced;
    }

    /// <summary>Drops the input samples no future output can reach, keeping the filter window.</summary>
    private void Consume()
    {
        var keepFrom = (int)Math.Floor(_position) - _leftWing;
        if (keepFrom <= 0) return;
        if (keepFrom > _workPairs) keepFrom = _workPairs;

        var remaining = _workPairs - keepFrom;
        if (remaining > 0)
        {
            Array.Copy(_real, keepFrom, _real, 0, remaining);
            Array.Copy(_imag, keepFrom, _imag, 0, remaining);
        }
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
    /// where a sample happens to land between two input samples. Rows are
    /// <see cref="_stride"/> long; the taps past <see cref="_taps"/> stay zero.
    /// </summary>
    private void BuildBank(double normalisedCutoff)
    {
        // The array is reused across rate changes: padding left over from a longer
        // row would otherwise turn into real taps.
        Array.Clear(_bank);
        var i0Beta = BesselI0(KaiserBeta);
        var halfWidth = _taps / 2.0;

        for (var phase = 0; phase < Phases; phase++)
        {
            var frac = (double)phase / Phases;
            var offset = phase * _stride;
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
