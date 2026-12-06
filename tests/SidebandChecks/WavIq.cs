using System.Buffers.Binary;
using System.Text;

namespace SidebandChecks;

/// <summary>
/// Streams the two-channel IQ WAV that SDR#'s baseband recorder writes (RIFF, or RF64 once
/// the file passes 4 GB, which SDR# uses from the start). PCM16 and float32 are accepted;
/// samples come out as interleaved I/Q floats scaled to ±1.
/// </summary>
internal sealed class WavIq : IDisposable
{
    private readonly FileStream _stream;
    private readonly int _bits;
    private readonly bool _float;
    private long _remaining;
    private byte[] _raw = Array.Empty<byte>();

    public int Rate { get; }
    public long ComplexSamples { get; }

    public WavIq(string path)
    {
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20);
        Span<byte> header = stackalloc byte[12];
        _stream.ReadExactly(header);
        var riff = Encoding.ASCII.GetString(header[..4]);
        if ((riff != "RIFF" && riff != "RF64") || Encoding.ASCII.GetString(header[8..12]) != "WAVE")
            throw new InvalidDataException("Not a WAV file.");

        long ds64Data = -1;
        int channels = 0, format = 0, rate = 0, bits = 0;
        Span<byte> chunk = stackalloc byte[8];
        while (true)
        {
            _stream.ReadExactly(chunk);
            var id = Encoding.ASCII.GetString(chunk[..4]);
            long size = BinaryPrimitives.ReadUInt32LittleEndian(chunk[4..]);
            if (id == "data")
            {
                if (size == 0xFFFFFFFF)
                {
                    if (ds64Data < 0) throw new InvalidDataException("RF64 data chunk without ds64.");
                    size = ds64Data;
                }
                _remaining = Math.Min(size, _stream.Length - _stream.Position);
                break;
            }

            var body = new byte[size];
            _stream.ReadExactly(body);
            if ((size & 1) != 0) _stream.ReadByte();
            if (id == "ds64") ds64Data = BinaryPrimitives.ReadInt64LittleEndian(body.AsSpan(8));
            else if (id == "fmt ")
            {
                format = BinaryPrimitives.ReadUInt16LittleEndian(body);
                channels = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(body.AsSpan(4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(14));
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(24));
            }
        }

        if (channels != 2) throw new InvalidDataException($"IQ needs 2 channels, found {channels}.");
        if (!(format == 1 && bits == 16) && !(format == 3 && bits == 32))
            throw new InvalidDataException($"Unsupported WAV sample format {format}/{bits} bits.");
        Rate = rate;
        _bits = bits;
        _float = format == 3;
        ComplexSamples = _remaining / (2 * bits / 8);
    }

    /// <summary>Reads up to <paramref name="maxComplex"/> IQ pairs; returns how many were read.</summary>
    public int Read(Span<float> destination, int maxComplex)
    {
        var bytesPerPair = 2 * _bits / 8;
        var want = (int)Math.Min((long)maxComplex * bytesPerPair, _remaining);
        want -= want % bytesPerPair;
        if (want <= 0) return 0;
        if (_raw.Length < want) _raw = new byte[want];
        _stream.ReadExactly(_raw, 0, want);
        _remaining -= want;

        var pairs = want / bytesPerPair;
        if (_float)
        {
            for (var i = 0; i < pairs * 2; i++)
                destination[i] = BinaryPrimitives.ReadSingleLittleEndian(_raw.AsSpan(i * 4));
        }
        else
        {
            for (var i = 0; i < pairs * 2; i++)
                destination[i] = BinaryPrimitives.ReadInt16LittleEndian(_raw.AsSpan(i * 2)) / 32768f;
        }
        return pairs;
    }

    public void Dispose() => _stream.Dispose();
}
