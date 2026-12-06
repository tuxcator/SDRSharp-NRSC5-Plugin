// Feeds a recorded IQ WAV through the plugin's mixer and resampler into one libnrsc5.dll and
// reports what came out. One DLL per process: the reference and the patched build share a
// file name, so they are compared from separate runs (see Run-SidebandChecks.ps1).
//
//   SidebandChecks --dll <libnrsc5.dll> --wav <iq.wav> --offset <Hz>
//                  [--lower 0|1] [--upper 0|1] [--interferer <+Hz|-Hz> --level <dB>]
//                  [--probe] [--pcm-hash] [--try-both-off] [--seconds <s>]
//                  [--iq-keep lower|upper] [--cw] [--snr <dB>]
//
// --offset is the station relative to the recording's centre (SDR#: VFO minus centre).
// --interferer is relative to the station; --level is the interferer's power over the power
// the recording carries in that side's 129-198 kHz sideband band.
// --iq-keep removes the other sideband from the IQ before libnrsc5 (SDRust's way; RF terms,
// lower = below the carrier) so the stock DLL can be compared with the patched one.
// --cw makes the interferer a plain carrier (diagnostics only).
// --snr adds white noise: that many dB below the recording's own power in one sideband band.
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using SDRSharp.NRSC5;
using SidebandChecks;

var options = Options.Parse(args);
var library = NativeLibrary.Load(Path.GetFullPath(options.Dll));
var supported = NativeLibrary.TryGetExport(library, "nrsc5_set_sidebands", out var setSidebandsPtr);

if (options.Probe)
{
    Console.WriteLine(supported ? "sidebands=supported" : "sidebands=unsupported");
    return 0;
}

var wantsSidebands = options.Lower is not null || options.Upper is not null || options.TryBothOff;
if (wantsSidebands && !supported)
{
    Console.WriteLine("unsupported");
    return 2;
}

unsafe
{
    var open = (delegate* unmanaged[Cdecl]<IntPtr*, int>)NativeLibrary.GetExport(library, "nrsc5_open_pipe");
    var close = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(library, "nrsc5_close");
    var start = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(library, "nrsc5_start");
    var stop = (delegate* unmanaged[Cdecl]<IntPtr, void>)NativeLibrary.GetExport(library, "nrsc5_stop");
    var setMode = (delegate* unmanaged[Cdecl]<IntPtr, int, int>)NativeLibrary.GetExport(library, "nrsc5_set_mode");
    var setCallback = (delegate* unmanaged[Cdecl]<IntPtr, delegate* unmanaged[Cdecl]<IntPtr, IntPtr, void>, IntPtr, void>)
        NativeLibrary.GetExport(library, "nrsc5_set_callback");
    var pipe = (delegate* unmanaged[Cdecl]<IntPtr, float*, uint, int>)NativeLibrary.GetExport(library, "nrsc5_pipe_samples_cf32");
    var setSidebands = (delegate* unmanaged[Cdecl]<IntPtr, int, int, int>)setSidebandsPtr;

    IntPtr state;
    if (open(&state) != 0 || state == IntPtr.Zero) throw new InvalidOperationException("nrsc5_open_pipe failed");
    setCallback(state, &Results.OnEvent, IntPtr.Zero);
    if (setMode(state, 0) != 0) throw new InvalidOperationException("nrsc5_set_mode failed");
    start(state);

    if (options.TryBothOff) Console.Write($"both_off={setSidebands(state, 0, 0)} ");
    if (options.Lower is not null || options.Upper is not null)
    {
        var result = setSidebands(state, options.Lower ?? 1, options.Upper ?? 1);
        if (result != 0) throw new InvalidOperationException($"nrsc5_set_sidebands returned {result}");
    }

    using var wav = new WavIq(options.Wav);
    FmInterferer? interferer = null;
    var levelNote = "";
    WhiteNoise? noise = null;
    if (options.SnrDb is { } snr)
    {
        // Per-sideband SNR: noise power inside one 69 kHz sideband band over the recording's own
        // power there (lower side of the station).
        var band = BandPower.Measure(options.Wav, options.OffsetHz - 198_402, options.OffsetHz - 129_361, 2.0);
        var sigma2 = band * Math.Pow(10, -snr / 10) * wav.Rate / (198_402 - 129_361);
        noise = new WhiteNoise(Math.Sqrt(sigma2 / 2), seed: 77);
        levelNote += $" snr_db={snr:0.0}";
    }
    if (options.InterfererHz is { } relative)
    {
        var upperSide = relative > 0;
        var low = options.OffsetHz + (upperSide ? 129_361 : -198_402);
        var high = options.OffsetHz + (upperSide ? 198_402 : -129_361);
        var sideband = BandPower.Measure(options.Wav, low, high, 2.0);
        var amplitude = Math.Sqrt(sideband * Math.Pow(10, options.LevelDb / 10));
        interferer = new FmInterferer(wav.Rate, options.OffsetHz + relative, amplitude, seed: 2026);
        levelNote = $" sideband_dbfs={10 * Math.Log10(sideband):0.0} interferer_dbfs={20 * Math.Log10(amplitude):0.0}";
    }

    var mixer = new IqMixer();
    var resampler = new PolyphaseResampler();
    var iqKeep = options.IqKeep is { } keep ? new SidebandKeepFilter(Nrsc5Native.NativeFmSampleRate, upper: keep == "upper") : null;
    const int Block = 32768;
    var input = new float[Block * 2];
    var output = new float[65536];
    long consumed = 0;
    var limit = options.Seconds is { } s ? (long)(s * wav.Rate) : long.MaxValue;
    while (consumed < limit)
    {
        var n = wav.Read(input, (int)Math.Min(Block, limit - consumed));
        if (n == 0) break;
        consumed += n;
        interferer?.AddTo(input.AsSpan(0, n * 2));
        noise?.AddTo(input.AsSpan(0, n * 2));
        resampler.Configure(wav.Rate, Nrsc5Native.NativeFmSampleRate);
        resampler.PrepareInput(n, out var real, out var imag);
        mixer.Process(new ReadOnlySpan<float>(input, 0, n * 2), real, imag, options.OffsetHz, wav.Rate);
        var produced = resampler.ProcessPrepared(n, ref output);
        iqKeep?.Process(output.AsSpan(0, produced * 2));
        if (produced > 0)
            fixed (float* samples = output)
                pipe(state, samples, (uint)(produced * 2));
    }

    stop(state);
    close(state);
    Console.WriteLine(Results.Summary(options.PcmHash) + levelNote);
}
NativeLibrary.Free(library);
return 0;

internal sealed record Options(string Dll, string Wav, double OffsetHz, int? Lower, int? Upper,
    double? InterfererHz, double LevelDb, bool Probe, bool PcmHash, bool TryBothOff, double? Seconds, string? IqKeep, double? SnrDb)
{
    public static Options Parse(string[] args)
    {
        string? dll = null, wav = null, iqKeep = null;
        double offset = 0, level = 0;
        double? interferer = null, seconds = null, snrDb = null;
        int? lower = null, upper = null;
        bool probe = false, hash = false, bothOff = false;
        for (var i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value");
            double Number() => double.Parse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture);
            switch (args[i])
            {
                case "--dll": dll = Next(); break;
                case "--wav": wav = Next(); break;
                case "--offset": offset = Number(); break;
                case "--lower": lower = (int)Number(); break;
                case "--upper": upper = (int)Number(); break;
                case "--interferer": interferer = Number(); break;
                case "--level": level = Number(); break;
                case "--seconds": seconds = Number(); break;
                case "--probe": probe = true; break;
                case "--pcm-hash": hash = true; break;
                case "--try-both-off": bothOff = true; break;
                case "--cw": FmInterferer.RmsDeviationHz = 0; break;
                case "--snr": snrDb = Number(); break;
                case "--iq-keep": iqKeep = Next() is "lower" or "upper" ? args[i] : throw new ArgumentException("--iq-keep takes lower or upper"); break;
                default: throw new ArgumentException($"Unknown option {args[i]}");
            }
        }
        if (dll is null) throw new ArgumentException("--dll is required");
        if (!probe && wav is null) throw new ArgumentException("--wav is required");
        return new Options(dll, wav ?? "", offset, lower, upper, interferer, level, probe, hash, bothOff, seconds, iqKeep, snrDb);
    }
}

internal static class Results
{
    private static int _sync, _lost;
    private static readonly long[] AudioFrames = new long[8];
    private static double _berSum, _merLowerSum, _merUpperSum;
    private static int _berCount, _merCount;
    private static readonly IncrementalHash Pcm = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    public static void OnEvent(IntPtr evt, IntPtr opaque)
    {
        var union = evt + Nrsc5Layout.Union;
        switch ((Nrsc5Event)Marshal.ReadInt32(evt))
        {
            case Nrsc5Event.Sync: _sync++; break;
            case Nrsc5Event.LostSync: _lost++; break;
            case Nrsc5Event.Ber:
                _berSum += BitConverter.Int32BitsToSingle(Marshal.ReadInt32(union, Nrsc5Layout.BerCber));
                _berCount++;
                break;
            case Nrsc5Event.Mer:
                _merLowerSum += BitConverter.Int32BitsToSingle(Marshal.ReadInt32(union, Nrsc5Layout.MerLower));
                _merUpperSum += BitConverter.Int32BitsToSingle(Marshal.ReadInt32(union, Nrsc5Layout.MerUpper));
                _merCount++;
                break;
            case Nrsc5Event.Audio:
                var program = Marshal.ReadInt32(union, Nrsc5Layout.AudioProgram);
                if (program is >= 0 and < 8) AudioFrames[program]++;
                var data = Marshal.ReadIntPtr(union, Nrsc5Layout.AudioData);
                var count = (int)Marshal.ReadInt64(union, Nrsc5Layout.AudioCount);
                Span<byte> tag = stackalloc byte[4];
                BitConverter.TryWriteBytes(tag, program);
                Pcm.AppendData(tag);
                unsafe { Pcm.AppendData(new ReadOnlySpan<byte>((void*)data, count * sizeof(short))); }
                break;
        }
    }

    public static string Summary(bool withHash)
    {
        var ber = _berCount == 0 ? double.NaN : _berSum / _berCount;
        var merL = _merCount == 0 ? double.NaN : _merLowerSum / _merCount;
        var merU = _merCount == 0 ? double.NaN : _merUpperSum / _merCount;
        var line = string.Create(CultureInfo.InvariantCulture,
            $"sync={_sync} lost={_lost} audio_frames={AudioFrames[0]} hd2_frames={AudioFrames[1]} hd3_frames={AudioFrames[2]} ber={ber:0.000000} mer_l={merL:0.00} mer_u={merU:0.00}");
        if (withHash) line += " pcm_sha256=" + Convert.ToHexString(Pcm.GetHashAndReset()).ToLowerInvariant();
        return line;
    }
}
