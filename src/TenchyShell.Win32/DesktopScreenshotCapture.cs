using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using TenchyShell.Core.Screenshots;
using TenchyShell.Core.Windows;

namespace TenchyShell.Win32;

// El DIB posee sus píxeles. Nunca se expone un puntero sin mantener vivo el handle.
internal sealed class ScreenshotDibHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal IntPtr Bits { get; set; }

    // El marshaller crea el propietario antes de invocar CreateDIBSection.
    public ScreenshotDibHandle() : base(true) { }

    protected override bool ReleaseHandle() => NativeMethods.DeleteObject(handle);
}

internal readonly ref struct ScreenshotPixelAccess
{
    private readonly ScreenshotDibHandle owner;
    private readonly int length;
    internal IntPtr Pointer => owner.Bits;
    internal unsafe Span<byte> Bytes => new((void*)Pointer, length);

    internal ScreenshotPixelAccess(ScreenshotDibHandle owner, int length)
    {
        var acquired = false;
        owner.DangerousAddRef(ref acquired);
        this.owner = owner;
        this.length = length;
    }

    public void Dispose() => owner.DangerousRelease();
}

internal sealed class ScreenshotPixels : IDisposable
{
    private readonly ScreenshotDibHandle dib;
    internal WindowRect Bounds { get; }
    internal WindowRect[] Monitors { get; }
    internal ScreenshotSize Size { get; }

    private ScreenshotPixels(WindowRect bounds, WindowRect[] monitors, ScreenshotSize size, ScreenshotDibHandle dib)
    {
        Bounds = bounds;
        Monitors = monitors;
        Size = size;
        this.dib = dib;
    }

    internal static ScreenshotPixels Create(WindowRect bounds, WindowRect[] monitors, ScreenshotSize size, IntPtr dc = default)
    {
        if (!ScreenshotGeometry.TryGetSize(bounds, out var expected) || expected != size)
            throw new ArgumentOutOfRangeException(nameof(size));
        var info = new NativeMethods.ScreenshotBitmapInfo
        {
            Size = 40, Width = size.Width, Height = -size.Height, Planes = 1, BitCount = 32,
            ImageSize = (uint)size.Bytes
        };
        var handle = NativeMethods.CreateOwnedScreenshotDib(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            if (handle.IsInvalid) throw ScreenshotFailure.Last("dib_create");
            if (bits == IntPtr.Zero) throw ScreenshotFailure.Last("dib_bits");
            handle.Bits = bits;
            var pixels = new ScreenshotPixels(bounds, monitors, size, handle);
            // Los huecos quedan negros. Capture normaliza el alfa después de BitBlt.
            using var access = pixels.Acquire();
            access.Bytes.Clear();
            return pixels;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    internal ScreenshotPixelAccess Acquire() => new(dib, Size.Bytes);
    internal IntPtr Bitmap => dib.DangerousGetHandle(); // Solo durante Capture, antes de transferir la propiedad.

    internal NativeMethods.ScreenshotBitmapInfo BitmapInfo => new()
    {
        Size = 40, Width = Size.Width, Height = -Size.Height, Planes = 1, BitCount = 32,
        ImageSize = (uint)Size.Bytes
    };

    internal ScreenshotPixels Crop(WindowRect rect)
    {
        if (!ScreenshotGeometry.TryGetSize(rect, out var size) || rect.Left < Bounds.Left ||
            rect.Top < Bounds.Top || rect.Right > Bounds.Right || rect.Bottom > Bounds.Bottom)
            throw new ArgumentOutOfRangeException(nameof(rect));
        var crop = Create(rect, [rect], size);
        try
        {
            using var source = Acquire();
            using var destination = crop.Acquire();
            for (var row = 0; row < size.Height; row++)
                source.Bytes.Slice(checked((rect.Top - Bounds.Top + row) * Size.Stride + (rect.Left - Bounds.Left) * 4), size.Stride)
                    .CopyTo(destination.Bytes.Slice(row * size.Stride, size.Stride));
            return crop;
        }
        catch
        {
            crop.Dispose();
            throw;
        }
    }

    internal unsafe void CopyTo(IntPtr destination)
    {
        using var access = Acquire();
        access.Bytes.CopyTo(new Span<byte>((void*)destination, Size.Bytes));
    }

    public void Dispose() => dib.Dispose();
}

internal sealed class ScreenshotFailure(string stage, int code) : Exception
{
    internal string Stage { get; } = stage;
    internal int Code { get; } = code;
    internal static ScreenshotFailure Last(string stage) => new(stage, Marshal.GetLastWin32Error());
}

internal sealed class DesktopScreenshotCapture
{
    private readonly MonitorService monitors = new();

    internal WindowRect[] GetMonitorAreas()
    {
        if (!NativeMethods.AreDpiAwarenessContextsEqual(NativeMethods.GetThreadDpiAwarenessContext(),
            NativeMethods.DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
            throw new ScreenshotFailure("dpi_context", 0);
        var all = monitors.GetAll();
        if (all.Count == 0 || all.Count != NativeMethods.GetSystemMetrics(80))
            throw new ScreenshotFailure("monitor_enumeration", 0);
        var areas = all.Select(m => m.MonitorArea).ToArray();
        if (!ScreenshotGeometry.TryGetBounds(areas, out var bounds) ||
            bounds.Left != NativeMethods.GetSystemMetrics(76) || bounds.Top != NativeMethods.GetSystemMetrics(77) ||
            bounds.Width != NativeMethods.GetSystemMetrics(78) || bounds.Height != NativeMethods.GetSystemMetrics(79))
            throw new ScreenshotFailure("monitor_bounds", 0);
        return areas;
    }

    internal ScreenshotPixels Capture()
    {
        var areas = GetMonitorAreas();
        if (!ScreenshotGeometry.TryGetBounds(areas, out var bounds) || !ScreenshotGeometry.TryGetSize(bounds, out var size))
            throw new ScreenshotFailure("dimensions", 0);
        var screen = NativeMethods.GetDC(IntPtr.Zero);
        if (screen == IntPtr.Zero) throw ScreenshotFailure.Last("screen_dc");
        IntPtr memory = IntPtr.Zero, previous = IntPtr.Zero;
        ScreenshotPixels? pixels = null;
        try
        {
            memory = NativeMethods.CreateCompatibleDC(screen);
            if (memory == IntPtr.Zero) throw ScreenshotFailure.Last("memory_dc");
            pixels = ScreenshotPixels.Create(bounds, areas, size, screen);
            previous = NativeMethods.SelectObject(memory, pixels.Bitmap);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1))
            {
                previous = IntPtr.Zero;
                throw ScreenshotFailure.Last("dib_select");
            }
            foreach (var area in areas)
                if (!NativeMethods.BitBlt(memory, area.Left - bounds.Left, area.Top - bounds.Top,
                    area.Width, area.Height, screen, area.Left, area.Top, 0x40CC0020))
                    throw ScreenshotFailure.Last("desktop_copy");
            if (!NativeMethods.GdiFlush()) throw ScreenshotFailure.Last("gdi_flush");
            using (var access = pixels.Acquire())
            {
                var words = MemoryMarshal.Cast<byte, uint>(access.Bytes);
                for (var i = 0; i < words.Length; i++) words[i] |= 0xff000000;
            }
            if (!areas.SequenceEqual(GetMonitorAreas())) throw new ScreenshotFailure("topology_changed", 0);
            var result = pixels;
            pixels = null;
            return result;
        }
        finally
        {
            // Incluso si falla la restauración, eliminar el DC deselecciona el bitmap.
            if (previous != IntPtr.Zero) NativeMethods.SelectObject(memory, previous);
            if (memory != IntPtr.Zero) NativeMethods.DeleteDC(memory);
            pixels?.Dispose();
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }
}
