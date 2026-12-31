using TenchyShell.Core.Windows;

namespace TenchyShell.Core.Screenshots;

public readonly record struct ScreenshotSize(int Width, int Height, int Stride, int Bytes);

public static class ScreenshotGeometry
{
    public static bool TryGetSize(WindowRect rect, out ScreenshotSize size)
    {
        size = default;
        try
        {
            var width = checked(rect.Right - rect.Left);
            var height = checked(rect.Bottom - rect.Top);
            if (width <= 0 || height <= 0) return false;
            var stride = checked(width * 4);
            var bytes = checked(stride * height);
            if (bytes > Array.MaxLength) return false;
            size = new(width, height, stride, bytes);
            return true;
        }
        catch (OverflowException) { return false; }
    }

    public static bool TryGetBounds(IReadOnlyList<WindowRect> monitors, out WindowRect bounds)
    {
        bounds = default;
        if (monitors.Count == 0 || monitors.Any(rect => !TryGetSize(rect, out _))) return false;
        bounds = new(monitors.Min(rect => rect.Left), monitors.Min(rect => rect.Top),
            monitors.Max(rect => rect.Right), monitors.Max(rect => rect.Bottom));
        return TryGetSize(bounds, out _);
    }

    // El cursor identifica píxeles. Los bordes derecho e inferior del resultado son exclusivos.
    public static bool TrySelect(int x1, int y1, int x2, int y2, IReadOnlyList<WindowRect> monitors, out WindowRect selection)
    {
        selection = default;
        if (!TryGetBounds(monitors, out var bounds)) return false;
        var left = Math.Max(Math.Min(x1, x2), bounds.Left);
        var top = Math.Max(Math.Min(y1, y2), bounds.Top);
        var right = Math.Min((long)Math.Max(x1, x2) + 1, bounds.Right);
        var bottom = Math.Min((long)Math.Max(y1, y2) + 1, bounds.Bottom);
        if (right <= left || bottom <= top) return false;
        var candidate = new WindowRect(left, top, (int)right, (int)bottom);
        if (!TryGetSize(candidate, out _) || !monitors.Any(monitor =>
            candidate.Left < monitor.Right && candidate.Right > monitor.Left &&
            candidate.Top < monitor.Bottom && candidate.Bottom > monitor.Top)) return false;
        selection = candidate;
        return true;
    }
}
