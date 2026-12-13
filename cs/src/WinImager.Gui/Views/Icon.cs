using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace WinImager.Gui.Views;

/// <summary>Vektorsymbol (Radix Icons). Die Farbe kommt aus der geerbten Textfarbe (TextElement.Foreground),
/// folgt also Schaltflaechen-Zustaenden und Themes ohne eigene Trigger. Der Name steht in <see cref="Kind"/>, z. B. "Rocket".</summary>
public sealed class Icon : FrameworkElement
{
    const double Grid = 15;   // Raster der Radix-Pfade
    static readonly Dictionary<string, Geometry?> Cache = new(StringComparer.Ordinal);

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(Icon),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsRender, (d, _) => ((Icon)d).Resolve()));

    public static readonly DependencyProperty ForegroundProperty =
        TextElement.ForegroundProperty.AddOwner(typeof(Icon),
            new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    public static readonly DependencyProperty SizeProperty = DependencyProperty.Register(
        nameof(Size), typeof(double), typeof(Icon),
        new FrameworkPropertyMetadata(16.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    Geometry? _geometry;

    public Icon() { IsHitTestVisible = false; SnapsToDevicePixels = true; Resolve(); }

    public string Kind { get => (string)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    /// <summary>Kantenlaenge in Pixeln (Standard 16).</summary>
    public double Size { get => (double)GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    void Resolve()
    {
        _geometry = Lookup(Kind);
        InvalidateVisual();
    }

    static Geometry? Lookup(string? kind)
    {
        if (string.IsNullOrEmpty(kind)) return null;
        if (Cache.TryGetValue(kind, out var g)) return g;
        g = null;
        if (IconData.Paths.TryGetValue(kind, out var data))
        {
            g = Geometry.Parse("F0 " + data);   // F0 = gerade-ungerade Fuellregel
            g.Freeze();
        }
        Cache[kind] = g;
        return g;
    }

    protected override System.Windows.Size MeasureOverride(System.Windows.Size availableSize) => new(Size, Size);

    protected override void OnRender(DrawingContext dc)
    {
        if (_geometry == null) return;
        var side = Math.Min(RenderSize.Width, RenderSize.Height);
        if (side <= 0) return;
        var scale = side / Grid;
        dc.PushTransform(new TranslateTransform((RenderSize.Width - side) / 2, (RenderSize.Height - side) / 2));
        dc.PushTransform(new ScaleTransform(scale, scale));
        dc.DrawGeometry(Foreground, null, _geometry);
        dc.Pop();
        dc.Pop();
    }
}
