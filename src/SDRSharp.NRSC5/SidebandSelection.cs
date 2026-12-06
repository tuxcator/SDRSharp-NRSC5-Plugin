namespace SDRSharp.NRSC5;

/// <summary>
/// Which HD sidebands the decoder uses, in RF terms: <see cref="Lower"/> is the one below the
/// carrier, on the left of SDR#'s spectrum. The choice holds for the tuned station only: tuning
/// another one brings both back. Thread-safe: the panel writes it on the UI thread and the engine
/// applies it on the decoder thread.
/// </summary>
internal sealed class SidebandSelection
{
    // Same threshold as Nrsc5Engine uses to tell a new station from fine tuning.
    private const long StationStepHz = 50_000;

    private readonly object _gate = new();
    private bool _lower = true;
    private bool _upper = true;
    private bool _pending;
    // Last frequency heard, and the one where a sideband was switched off (0 while both are on).
    // The distance counts from the anchor, not from the previous step, so tuning across in 10 kHz
    // steps still reaches "another station".
    private long _tunedHz;
    private long _anchorHz;

    /// <summary>Raised, outside the lock, after the selection actually changed.</summary>
    public event Action? Changed;

    public bool Lower { get { lock (_gate) return _lower; } }

    public bool Upper { get { lock (_gate) return _upper; } }

    /// <summary>Sets both sidebands; refuses (returns false, changes nothing) to switch both off.</summary>
    public bool TrySet(bool lower, bool upper)
    {
        if (!lower && !upper) return false;
        bool changed;
        lock (_gate)
        {
            changed = Store(lower, upper);
            if (lower && upper) _anchorHz = 0;
            else if (_anchorHz == 0) _anchorHz = _tunedHz;
        }
        if (changed) Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Brings both sidebands back once the tuner is more than 50 kHz from the frequency where one
    /// was switched off. Returns true when that changed something; fine tuning does not.
    /// </summary>
    public bool OnStationChanged(long previousHz, long newHz)
    {
        lock (_gate)
        {
            _tunedHz = newHz;
            if (_lower && _upper) return false;
            // Switched off before the plugin heard any frequency: it was where the tuner came from.
            if (_anchorHz == 0) _anchorHz = previousHz;
            if (_anchorHz == 0 || Math.Abs(newHz - _anchorHz) <= StationStepHz) return false;
            Store(true, true);
            _anchorHz = 0;
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>A new libnrsc5 session starts with both sidebands: the choice has to be applied again.</summary>
    public void MarkSessionRestarted()
    {
        lock (_gate) _pending = true;
    }

    /// <summary>The current choice, and true once after each change or session restart.</summary>
    public bool TakePending(out bool lower, out bool upper)
    {
        lock (_gate)
        {
            lower = _lower;
            upper = _upper;
            if (!_pending) return false;
            _pending = false;
            return true;
        }
    }

    /// <summary>
    /// RF choice to <c>nrsc5_set_sidebands</c> arguments. NRSC-5 FM is spectrally inverted:
    /// libnrsc5's lower sideband is the one above the carrier.
    /// </summary>
    internal static (int Lower, int Upper) ToNative(bool lower, bool upper) => (upper ? 1 : 0, lower ? 1 : 0);

    /// <summary>libnrsc5's MER event (NRSC-5 terms) to RF terms, for the panel and the spectrum.</summary>
    internal static (float Lower, float Upper) MerToRf(float nrsc5Lower, float nrsc5Upper) => (nrsc5Upper, nrsc5Lower);

    /// <summary>
    /// The "MER L / U" card, in RF terms. A switched-off sideband's MER goes in brackets rather
    /// than away: libnrsc5 still measures it, and it climbing back is the sign the foreign station
    /// has gone. Brackets, not a word, because the card ellipsizes anything much longer.
    /// </summary>
    internal static string MerCardText(float lower, float upper, bool lowerOn, bool upperOn, IFormatProvider culture)
    {
        return $"{Side(lower, lowerOn)} / {Side(upper, upperOn)} dB";

        string Side(float mer, bool on)
        {
            var text = mer.ToString("0.0", culture);
            return on ? text : "(" + text + ")";
        }
    }

    private bool Store(bool lower, bool upper)
    {
        lock (_gate)
        {
            if (_lower == lower && _upper == upper) return false;
            _lower = lower;
            _upper = upper;
            _pending = true;
            return true;
        }
    }
}
