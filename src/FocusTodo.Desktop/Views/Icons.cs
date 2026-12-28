using Avalonia.Layout;
using Avalonia.Media;

namespace FocusTodo.Desktop.Views;

internal static class Icons
{
    public static AppIcon Create(AppIconKind kind, double size = 16, IBrush? foreground = null, double stroke = 1.75)
    {
        var icon = new AppIcon
        {
            Kind = kind,
            Size = size,
            StrokeWidth = stroke,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            IsHitTestVisible = false
        };
        if (foreground != null) icon.Foreground = foreground;
        return icon;
    }
}
