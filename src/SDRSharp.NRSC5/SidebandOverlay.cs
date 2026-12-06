using System.Drawing;
using System.Drawing.Drawing2D;
using SDRSharp.Common;
using SDRSharp.PanView;

namespace SDRSharp.NRSC5;

/// <summary>
/// Lights the HD sidebands on SDR#'s spectrum: light green where the decoder is listening,
/// grey hatching with "OFF" where the listener switched a sideband off. Each zone is captioned
/// with its MER, like SDRust's "HD inf / HD sup" chips. Drawn in the background pass, so the
/// spectrum trace stays on top of it.
/// </summary>
internal sealed partial class SidebandOverlay : IDisposable
{
    // SDR# keeps the grid this far from every edge; the margins carry the frequency axis, the
    // VFO label and RDS, so the zones stay inside the grid and leave them readable.
    private const int Margin = Waterfall.AxisMargin;

    private readonly ISharpControl _control;
    private readonly Nrsc5Engine _engine;
    private static readonly StringFormat Centered = new() { Alignment = StringAlignment.Center };

    // Light green: over SDR#'s near-black grid a fainter fill reads as dark green, so the
    // zone gets a stronger fill plus a bright edge on each side.
    private readonly SolidBrush _active = new(Color.FromArgb(100, 144, 238, 144));
    private readonly Pen _activeEdge = new(Color.FromArgb(210, 144, 238, 144));
    private readonly HatchBrush _off = new(HatchStyle.BackwardDiagonal, Color.FromArgb(110, 150, 150, 150), Color.FromArgb(35, 110, 110, 110));
    private readonly SolidBrush _activeText = new(Color.FromArgb(235, 144, 238, 144));
    private readonly SolidBrush _offText = new(Color.FromArgb(235, 200, 200, 200));
    private bool _attached;
    // SDR# paints the spectrum background into a cache and asks again only when its own state
    // changes (VFO, zoom, size). The decoder's state is not its own, so the overlay remembers
    // what it last drew and asks for a repaint when that would change.
    private SpectrumAnalyzer? _analyzer;
    private string _drawn = "";
    private int _repaintQueued;

    public SidebandOverlay(ISharpControl control, Nrsc5Engine engine)
    {
        _control = control;
        _engine = engine;
    }

    public void Attach()
    {
        if (_attached) return;
        _control.SpectrumAnalyzerBackgroundCustomPaint += OnBackgroundPaint;
        _engine.StatusChanged += OnStatusChanged;
        _attached = true;
    }

    public void Detach()
    {
        if (!_attached) return;
        _engine.StatusChanged -= OnStatusChanged;
        _control.SpectrumAnalyzerBackgroundCustomPaint -= OnBackgroundPaint;
        _attached = false;
    }

    // Any thread (the decoder raises most of these). Cheap when nothing visible changed.
    private void OnStatusChanged(Nrsc5Status status)
    {
        if (CurrentScene(status) == Volatile.Read(ref _drawn)) return;
        var analyzer = Volatile.Read(ref _analyzer);
        if (analyzer is null || Interlocked.Exchange(ref _repaintQueued, 1) == 1) return;
        try
        {
            analyzer.BeginInvoke(() =>
            {
                Volatile.Write(ref _repaintQueued, 0);
                if (_attached) _control.InvalidateSpectrumGraphics();
            });
        }
        catch (InvalidOperationException)
        {
            // No window handle (closing): nothing left to repaint.
            Volatile.Write(ref _repaintQueued, 0);
        }
    }

    private string CurrentScene(Nrsc5Status status)
    {
        var (lowerOn, upperOn) = SidesOn();
        return Scene(_engine.Enabled, lowerOn, upperOn,
            status.Synced ? status.MerLower : null, status.Synced ? status.MerUpper : null);
    }

    private (bool Lower, bool Upper) SidesOn()
    {
        var selectable = Nrsc5Native.SupportsSidebandSelection;
        return (!selectable || _engine.Sidebands.Lower, !selectable || _engine.Sidebands.Upper);
    }

    public void Dispose()
    {
        Detach();
        _active.Dispose();
        _activeEdge.Dispose();
        _off.Dispose();
        _activeText.Dispose();
        _offText.Dispose();
    }

    private void OnBackgroundPaint(object sender, CustomPaintEventArgs e)
    {
        if (sender is not SpectrumAnalyzer analyzer) return;
        Volatile.Write(ref _analyzer, analyzer);
        var status = _engine.Status;
        Volatile.Write(ref _drawn, CurrentScene(status));
        if (!_engine.Enabled) return;
        try
        {
            Paint(analyzer, e.Graphics, status);
        }
        catch (Exception ex)
        {
            // A guest must never break SDR#'s own painting; leave a trace and skip this frame.
            if (MetadataTrace.Enabled) MetadataTrace.Write($"SIDE overlay paint failed: {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void Paint(SpectrumAnalyzer analyzer, Graphics g, Nrsc5Status status)
    {
        // The grid: the frequencies on screen, never past the margins.
        var centre = analyzer.DisplayCenterFrequencyEx;
        var half = analyzer.DisplayedBandwidthEx / 2;
        var size = analyzer.ClientSize;
        var left = Math.Max(Margin, analyzer.FrequencyToPoint(centre - half));
        var right = Math.Min(size.Width - Margin, analyzer.FrequencyToPoint(centre + half));
        if (!(right > left)) return;
        if (ClipSpan(Margin, size.Height - Margin, size.Height) is not { } rows) return;

        var vfo = _control.Frequency;
        var (lowerOn, upperOn) = SidesOn();
        Zone(g, analyzer, left, right, rows, vfo - OuterHz, vfo - InnerHz, upper: false,
            on: lowerOn, mer: status.Synced ? status.MerLower : null);
        Zone(g, analyzer, left, right, rows, vfo + InnerHz, vfo + OuterHz, upper: true,
            on: upperOn, mer: status.Synced ? status.MerUpper : null);
    }

    private void Zone(Graphics g, SpectrumAnalyzer analyzer, float left, float right, (float Top, float Bottom) rows,
        long lowHz, long highHz, bool upper, bool on, float? mer)
    {
        var span = ClipSpan(analyzer.FrequencyToPoint(lowHz) - left, analyzer.FrequencyToPoint(highHz) - left, right - left);
        if (span is not { } visible) return;

        var rect = new RectangleF(left + visible.Left, rows.Top, visible.Right - visible.Left, rows.Bottom - rows.Top);
        g.FillRectangle(on ? _active : _off, rect);
        if (on)
        {
            g.DrawLine(_activeEdge, rect.Left, rect.Top, rect.Left, rect.Bottom);
            g.DrawLine(_activeEdge, rect.Right - 1, rect.Top, rect.Right - 1, rect.Bottom);
        }

        // One line if it fits, else name and MER on two lines (a zone is ~65 px wide at SDR#'s
        // usual zoom), else just the name.
        var caption = Label(upper, on, mer);
        _ = DrawCaption(g, caption, rect, on)
            || DrawCaption(g, caption.Replace(" · ", "\n"), rect, on)
            || DrawCaption(g, on ? (upper ? "HD upper" : "HD lower") : "OFF", rect, on);
    }

    private bool DrawCaption(Graphics g, string caption, RectangleF zone, bool on)
    {
        var size = g.MeasureString(caption, PanelFonts.Small);
        if (size.Width > zone.Width || size.Height + 2 > zone.Height) return false;
        g.DrawString(caption, PanelFonts.Small, on ? _activeText : _offText,
            new RectangleF(zone.X, zone.Top + 2, zone.Width, size.Height), Centered);
        return true;
    }
}
