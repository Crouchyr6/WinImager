using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace WinImager.Gui.Views;

[ValueConversion(typeof(bool), typeof(Visibility))]
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value is true) != Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NonZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is int i && i > 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is int i && i == 0 ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class NullToVisibilityConverter : IValueConverter
{
    public bool Invert { get; set; }
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value != null) != Invert ? Visibility.Visible : Visibility.Collapsed;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Zusatzverhalten fuer Steuerelemente (angehaengte Eigenschaften).</summary>
public static class Behaviors
{
    // ---- Mausrad weitergeben, wenn ein inneres Scrollfeld am Anschlag ist (DataGrid/TextBox in der scrollenden Seite) ----
    public static readonly DependencyProperty ForwardWheelProperty =
        DependencyProperty.RegisterAttached("ForwardWheel", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnForwardWheelChanged));
    public static bool GetForwardWheel(DependencyObject d) => (bool)d.GetValue(ForwardWheelProperty);
    public static void SetForwardWheel(DependencyObject d, bool v) => d.SetValue(ForwardWheelProperty, v);

    static void OnForwardWheelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement el) return;
        el.PreviewMouseWheel -= OnPreviewMouseWheel;
        if (e.NewValue is true) el.PreviewMouseWheel += OnPreviewMouseWheel;
    }

    static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        if (root is ScrollViewer sv) return sv;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var r = FindScrollViewer(VisualTreeHelper.GetChild(root, i));
            if (r != null) return r;
        }
        return null;
    }

    static void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.Handled || sender is not UIElement el) return;
        var inner = FindScrollViewer(el);
        bool atEdge = inner == null || inner.ScrollableHeight <= 0 ||
                      (e.Delta > 0 && inner.VerticalOffset <= 0) || (e.Delta < 0 && inner.VerticalOffset >= inner.ScrollableHeight);
        if (!atEdge) return;
        e.Handled = true;
        var args = new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = sender };
        (VisualTreeHelper.GetParent(el) as UIElement)?.RaiseEvent(args);
    }

    // ---- Textfeld automatisch ans Ende scrollen (Live-Log) ----
    public static readonly DependencyProperty AutoScrollProperty =
        DependencyProperty.RegisterAttached("AutoScroll", typeof(bool), typeof(Behaviors), new PropertyMetadata(false, OnAutoScrollChanged));
    public static bool GetAutoScroll(DependencyObject d) => (bool)d.GetValue(AutoScrollProperty);
    public static void SetAutoScroll(DependencyObject d, bool v) => d.SetValue(AutoScrollProperty, v);

    static void OnAutoScrollChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBox tb) return;
        tb.TextChanged -= OnTextChanged;
        if (e.NewValue is true) { tb.TextChanged += OnTextChanged; tb.ScrollToEnd(); }
    }

    static void OnTextChanged(object sender, TextChangedEventArgs e) { if (sender is TextBox tb) tb.ScrollToEnd(); }
}
