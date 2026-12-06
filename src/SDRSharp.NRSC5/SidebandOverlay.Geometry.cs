using System.Globalization;

namespace SDRSharp.NRSC5;

// The pure half of the sideband overlay: no SDR# or WinForms types, so NativeSmoke can test it.
internal sealed partial class SidebandOverlay
{
    /// <summary>Primary main sidebands: subcarriers 356 to 546 × 744187.5 / 2048 Hz from the carrier.</summary>
    internal const long InnerHz = 129_361;
    internal const long OuterHz = 198_402;

    /// <summary>
    /// Orders two x positions and clips them to <c>[0, width]</c>. Null when nothing of the span
    /// is visible (zoomed in, VFO near the edge), when a position is NaN or the width is zero.
    /// </summary>
    internal static (float Left, float Right)? ClipSpan(float x1, float x2, float width)
    {
        if (float.IsNaN(x1) || float.IsNaN(x2) || !(width > 0)) return null;
        var left = Math.Max(0, Math.Min(x1, x2));
        var right = Math.Min(width, Math.Max(x1, x2));
        return right > left ? (left, right) : null;
    }

    /// <summary>
    /// What the zones show: both captions, or nothing with HD decoding off. SDR# caches the
    /// spectrum background, so it is painted again only when this changes; comparing captions
    /// rather than raw MER keeps a 0.01 dB wobble from repainting it.
    /// </summary>
    internal static string Scene(bool enabled, bool lowerOn, bool upperOn, float? merLower, float? merUpper) =>
        enabled ? Label(upper: false, lowerOn, merLower) + "\n" + Label(upper: true, upperOn, merUpper) : "";

    /// <summary>
    /// The zone's caption, as in SDRust's chips: "HD lower · 18.1 dB", "HD upper · OFF · 17.1 dB".
    /// A switched-off sideband keeps its MER: libnrsc5 still measures it, and it climbing back to
    /// the other one's is the sign the foreign station has gone.
    /// </summary>
    internal static string Label(bool upper, bool on, float? merDb)
    {
        var name = upper ? "HD upper" : "HD lower";
        if (!on) name += " · OFF";
        return merDb is { } mer && float.IsFinite(mer)
            ? name + " · " + mer.ToString("0.0", CultureInfo.InvariantCulture) + " dB"
            : name;
    }
}
