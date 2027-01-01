using System.Runtime.InteropServices;
using TenchyShell.Core.Windows;

namespace TenchyShell.Win32;

// El marco conserva las coordenadas originales. Solo el área de exclusión se limita al monitor.
internal readonly record struct ScreenshotPaintGeometry(WindowRect Frame, WindowRect Exclusion)
{
    internal static ScreenshotPaintGeometry? ForMonitor(WindowRect monitor, WindowRect? selection)
    {
        if (selection is not { } rect) return null;
        var left = Math.Max(monitor.Left, rect.Left);
        var top = Math.Max(monitor.Top, rect.Top);
        var right = Math.Min(monitor.Right, rect.Right);
        var bottom = Math.Min(monitor.Bottom, rect.Bottom);
        if (right <= left || bottom <= top) return null;
        return new(
            new WindowRect(rect.Left - monitor.Left, rect.Top - monitor.Top,
                rect.Right - monitor.Left, rect.Bottom - monitor.Top),
            new WindowRect(left - monitor.Left, top - monitor.Top, right - monitor.Left, bottom - monitor.Top));
    }
}

// Propietario del DC y del DIB de un píxel. El bitmap se deselecciona antes de liberarlo.
internal sealed class ScreenshotShade : IDisposable
{
    private IntPtr dc, bitmap, previous;

    internal ScreenshotShade()
    {
        try
        {
            dc = NativeMethods.CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw ScreenshotFailure.Last("selection_shade_dc");
            var info = new NativeMethods.ScreenshotBitmapInfo
            {
                Size = 40, Width = 1, Height = -1, Planes = 1, BitCount = 32, ImageSize = 4
            };
            bitmap = NativeMethods.CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || bits == IntPtr.Zero) throw ScreenshotFailure.Last("selection_shade_dib");
            Marshal.WriteInt32(bits, 0);
            previous = NativeMethods.SelectObject(dc, bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
            {
                previous = IntPtr.Zero;
                throw ScreenshotFailure.Last("selection_shade_select");
            }
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal void Apply(IntPtr destination, int width, int height)
    {
        var blend = new NativeMethods.ScreenshotBlendFunction { SourceConstantAlpha = 128 };
        if (!NativeMethods.AlphaBlend(destination, 0, 0, width, height, dc, 0, 0, 1, 1, blend))
            throw ScreenshotFailure.Last("selection_alpha_blend");
    }

    public void Dispose()
    {
        if (dc != IntPtr.Zero && previous != IntPtr.Zero) NativeMethods.SelectObject(dc, previous);
        previous = IntPtr.Zero;
        // Eliminar el DC primero también libera la selección si restaurarla falló.
        if (dc != IntPtr.Zero) { NativeMethods.DeleteDC(dc); dc = IntPtr.Zero; }
        if (bitmap != IntPtr.Zero) { NativeMethods.DeleteObject(bitmap); bitmap = IntPtr.Zero; }
    }
}
