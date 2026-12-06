using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace SDRSharp.NRSC5;

/// <summary>
/// A continuous complex oscillator, owned by the decoder thread. It shifts the VFO down to
/// DC and writes the result as two planes, one for I and one for Q, which is the layout the
/// resampler filters fastest: its dot products then need no shuffles at all. The engine
/// points the planes straight at the resampler's filter history, so a block is read once
/// and written once before filtering.
///
/// Up to Dev 4.0.0 the oscillator advanced one sample at a time, a complex multiply in
/// double precision per sample that no vector unit could share. Here it advances eight
/// samples at a time: each phasor of a group is the group's starting phasor times a fixed
/// rotation from a nine-entry table, all in double, and only the final value is rounded to
/// float. The phase stays exactly as continuous as before across blocks, recentring and
/// retunes, with fewer roundings rather than more.
/// </summary>
internal sealed class IqMixer
{
    /// <summary>Samples per phasor group: one AVX register of floats.</summary>
    private const int Group = 8;

    /// <summary>Groups between renormalisations of the phasor: the 4096 samples of 4.0.0.</summary>
    private const int NormalizeEvery = 512;

    // Phasor of the next sample, in double so the phase stays continuous for hours.
    private double _real = 1;
    private double _imag;
    private int _sinceNormalize;

    // e^(j*k*step) for k = 0..Group, rebuilt only when the offset or the rate changes.
    private readonly double[] _cos = new double[Group + 1];
    private readonly double[] _sin = new double[Group + 1];
    private double _tableStep = double.NaN;

    public void Reset()
    {
        _real = 1;
        _imag = 0;
        _sinceNormalize = 0;
    }

    /// <summary>
    /// Mixes interleaved IQ down by <paramref name="offsetHz"/> into separate I and Q planes.
    /// </summary>
    public void Process(ReadOnlySpan<float> input, Span<float> real, Span<float> imag, double offsetHz, double sampleRate)
    {
        var count = input.Length / 2;
        if ((input.Length & 1) != 0 || real.Length < count || imag.Length < count)
            throw new ArgumentException("IQ buffers must contain complete complex samples.");

        // At DC the oscillator must retain its phase after a spectrum recenter.
        // Only the initial/reset unity phase is an exact pass-through.
        if (offsetHz == 0 && _real == 1 && _imag == 0)
        {
            Deinterleave(input, real, imag);
            return;
        }

        PrepareTable(-2 * Math.PI * offsetHz / sampleRate);

        ref var source = ref MemoryMarshal.GetReference(input);
        ref var realOut = ref MemoryMarshal.GetReference(real);
        ref var imagOut = ref MemoryMarshal.GetReference(imag);
        var zr = _real;
        var zi = _imag;
        var sinceNormalize = _sinceNormalize;
        var groupCos = _cos[Group];
        var groupSin = _sin[Group];
        var index = 0;

        if (Avx2.IsSupported && Fma.IsSupported)
        {
            ref var cos = ref MemoryMarshal.GetArrayDataReference(_cos);
            ref var sin = ref MemoryMarshal.GetArrayDataReference(_sin);
            var cosLow = Vector256.LoadUnsafe(ref cos);
            var cosHigh = Vector256.LoadUnsafe(ref cos, 4);
            var sinLow = Vector256.LoadUnsafe(ref sin);
            var sinHigh = Vector256.LoadUnsafe(ref sin, 4);

            for (; index <= count - Group; index += Group)
            {
                // The eight phasors of this group, z * e^(j*k*step), rounded to float once.
                var vzr = Vector256.Create(zr);
                var vzi = Vector256.Create(zi);
                var c = Vector256.Create(
                    Avx.ConvertToVector128Single(Fma.MultiplyAddNegated(vzi, sinLow, vzr * cosLow)),
                    Avx.ConvertToVector128Single(Fma.MultiplyAddNegated(vzi, sinHigh, vzr * cosHigh)));
                var s = Vector256.Create(
                    Avx.ConvertToVector128Single(Fma.MultiplyAdd(vzi, cosLow, vzr * sinLow)),
                    Avx.ConvertToVector128Single(Fma.MultiplyAdd(vzi, cosHigh, vzr * sinHigh)));

                var offset = (nuint)(index * 2);
                Split(Vector256.LoadUnsafe(ref source, offset), Vector256.LoadUnsafe(ref source, offset + 8),
                    out var i, out var q);

                // (i + jq)(c + js) = (ic - qs) + j(is + qc)
                Fma.MultiplyAddNegated(q, s, i * c).StoreUnsafe(ref realOut, (nuint)index);
                Fma.MultiplyAdd(q, c, i * s).StoreUnsafe(ref imagOut, (nuint)index);

                Advance(ref zr, ref zi, groupCos, groupSin, ref sinceNormalize);
            }
        }

        // What is left of the block, or all of it without AVX2: the same grouped phasor,
        // so a block's tail continues exactly where the vector loop stopped.
        while (index < count)
        {
            var length = Math.Min(Group, count - index);
            for (var k = 0; k < length; k++)
            {
                var c = (float)(zr * _cos[k] - zi * _sin[k]);
                var s = (float)(zr * _sin[k] + zi * _cos[k]);
                var i = Unsafe.Add(ref source, (index + k) * 2);
                var q = Unsafe.Add(ref source, (index + k) * 2 + 1);
                Unsafe.Add(ref realOut, index + k) = i * c - q * s;
                Unsafe.Add(ref imagOut, index + k) = i * s + q * c;
            }
            Advance(ref zr, ref zi, _cos[length], _sin[length], ref sinceNormalize);
            index += length;
        }

        _real = zr;
        _imag = zi;
        _sinceNormalize = sinceNormalize;
    }

    /// <summary>
    /// Splits interleaved IQ into an I plane and a Q plane without changing a bit of it. Used
    /// by the pass-through above and by the resampler when it is handed interleaved samples.
    /// </summary>
    internal static void Deinterleave(ReadOnlySpan<float> input, Span<float> real, Span<float> imag)
    {
        var count = input.Length / 2;
        if (real.Length < count || imag.Length < count)
            throw new ArgumentException("IQ planes are too short for the input.");

        ref var source = ref MemoryMarshal.GetReference(input);
        ref var realOut = ref MemoryMarshal.GetReference(real);
        ref var imagOut = ref MemoryMarshal.GetReference(imag);
        var index = 0;
        if (Avx2.IsSupported)
        {
            for (; index <= count - Group; index += Group)
            {
                var offset = (nuint)(index * 2);
                Split(Vector256.LoadUnsafe(ref source, offset), Vector256.LoadUnsafe(ref source, offset + 8),
                    out var i, out var q);
                i.StoreUnsafe(ref realOut, (nuint)index);
                q.StoreUnsafe(ref imagOut, (nuint)index);
            }
        }
        for (; index < count; index++)
        {
            Unsafe.Add(ref realOut, index) = Unsafe.Add(ref source, index * 2);
            Unsafe.Add(ref imagOut, index) = Unsafe.Add(ref source, index * 2 + 1);
        }
    }

    /// <summary>
    /// Eight interleaved complex samples to eight I and eight Q. The in-lane shuffle leaves
    /// the 64-bit pairs in the order 0, 2, 1, 3; one cross-lane permute puts them back.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Split(Vector256<float> first, Vector256<float> second, out Vector256<float> i, out Vector256<float> q)
    {
        // first = i0 q0 i1 q1 | i2 q2 i3 q3, second = i4 q4 i5 q5 | i6 q6 i7 q7
        var evens = Avx.Shuffle(first, second, 0b10_00_10_00); // i0 i1 i4 i5 | i2 i3 i6 i7
        var odds = Avx.Shuffle(first, second, 0b11_01_11_01);  // q0 q1 q4 q5 | q2 q3 q6 q7
        i = Avx2.Permute4x64(evens.AsDouble(), 0b11_01_10_00).AsSingle();
        q = Avx2.Permute4x64(odds.AsDouble(), 0b11_01_10_00).AsSingle();
    }

    /// <summary>Moves the phasor on by one table rotation, renormalising now and then.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Advance(ref double real, ref double imag, double cos, double sin, ref int sinceNormalize)
    {
        var nextReal = real * cos - imag * sin;
        imag = real * sin + imag * cos;
        real = nextReal;
        // Bound roundoff over long listening sessions without trig per sample.
        if (++sinceNormalize == NormalizeEvery)
        {
            var gain = 1 / Math.Sqrt(real * real + imag * imag);
            real *= gain;
            imag *= gain;
            sinceNormalize = 0;
        }
    }

    /// <summary>
    /// The rotations from a group's first sample to each of the others, and to the next
    /// group. Taken from the angle directly rather than by repeated multiplication, so the
    /// table carries no accumulated error of its own.
    /// </summary>
    private void PrepareTable(double step)
    {
        if (step == _tableStep) return;
        _tableStep = step;
        for (var k = 0; k <= Group; k++) (_sin[k], _cos[k]) = Math.SinCos(k * step);
    }
}
