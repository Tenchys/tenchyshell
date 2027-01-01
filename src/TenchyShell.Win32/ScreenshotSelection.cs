using System.Runtime.InteropServices;
using TenchyShell.Core.Screenshots;
using TenchyShell.Core.Windows;

namespace TenchyShell.Win32;

internal sealed class ScreenshotSelection : IDisposable
{
    private readonly ScreenshotPixels pixels;
    private readonly Action<WindowRect?> completed;
    private readonly Action<string> report;
    private readonly NativeMethods.WindowProc procedure;
    private readonly string className = $"TenchyShell.Capture.{Guid.NewGuid():N}";
    private readonly List<IntPtr> windows = new();
    private readonly IntPtr module = NativeMethods.GetModuleHandle(null);
    private ScreenshotShade? shade;
    private IntPtr previousFocus, brush, captureWindow;
    private ushort atom;
    private bool active, dragging, closing;
    private bool restorePreviousFocus = true;
    private (int X, int Y) start;
    private WindowRect? selection;
    private Exception? startupFailure;

    internal ScreenshotSelection(ScreenshotPixels pixels, Action<WindowRect?> completed, Action<string> report)
    {
        this.pixels = pixels;
        this.completed = completed;
        this.report = report;
        procedure = WindowProcedure;
    }

    internal void Show()
    {
        previousFocus = NativeMethods.GetForegroundWindow();
        var cls = new NativeMethods.WindowClass
        {
            Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
            WindowProcedure = procedure, Instance = module, ClassName = className
        };
        atom = NativeMethods.RegisterClassEx(ref cls);
        if (atom == 0) throw ScreenshotFailure.Last("selection_class");
        brush = NativeMethods.CreateSolidBrush(0x00FFFFFF);
        if (brush == IntPtr.Zero) throw ScreenshotFailure.Last("selection_brush");
        shade = new ScreenshotShade();
        foreach (var area in pixels.Monitors)
        {
            var window = NativeMethods.CreateWindowEx(0x80 | 0x08, className, "TenchyShell",
                NativeMethods.WS_POPUP, area.Left, area.Top, area.Width, area.Height,
                IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (window == IntPtr.Zero) throw ScreenshotFailure.Last("selection_window");
            windows.Add(window);
        }
        foreach (var window in windows)
            if (!NativeMethods.SetWindowPos(window, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040))
                throw ScreenshotFailure.Last("selection_show");
        var target = windows[0];
        if (!NativeMethods.GetCursorPos(out var cursor)) throw ScreenshotFailure.Last("selection_cursor");
        {
            for (var i = 0; i < pixels.Monitors.Length; i++)
            {
                var area = pixels.Monitors[i];
                if (cursor.X >= area.Left && cursor.X < area.Right && cursor.Y >= area.Top && cursor.Y < area.Bottom)
                    target = windows[i];
            }
        }
        if (!NativeMethods.SetForegroundWindow(target)) throw new ScreenshotFailure("selection_focus", 0);
        NativeMethods.SetFocus(target);
        if (NativeMethods.GetFocus() != target) throw new ScreenshotFailure("selection_focus", 0);
        if (startupFailure is not null) throw startupFailure;
        active = true;
    }

    private IntPtr WindowProcedure(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == NativeMethods.WM_PAINT)
            {
                Paint(window);
                return IntPtr.Zero;
            }
            if (!active || closing) return NativeMethods.DefWindowProc(window, message, wParam, lParam);
            switch (message)
            {
                case 0x0100: // WM_KEYDOWN
                case 0x0104: // WM_SYSKEYDOWN
                    if (wParam.ToInt64() == 0x1B) { Finish(null); return IntPtr.Zero; }
                    break;
                case 0x0008: // WM_KILLFOCUS
                    if (!windows.Contains(wParam)) Finish(null, restoreFocus: false);
                    break;
                case 0x001C: // WM_ACTIVATEAPP
                    if (wParam == IntPtr.Zero) Finish(null, restoreFocus: false);
                    break;
                case 0x0215: // WM_CAPTURECHANGED
                    if (dragging) Finish(null);
                    break;
                case 0x007E: // WM_DISPLAYCHANGE
                case 0x02E0: // WM_DPICHANGED
                case 0x0011: // WM_QUERYENDSESSION
                case 0x0010: // WM_CLOSE
                    Finish(null);
                    return new IntPtr(1);
                case NativeMethods.WM_LBUTTONDOWN:
                    if (!dragging)
                    {
                        if (!NativeMethods.GetCursorPos(out var down)) throw ScreenshotFailure.Last("selection_cursor");
                        start = (down.X, down.Y);
                        captureWindow = window;
                        NativeMethods.SetCapture(window);
                        if (NativeMethods.GetCapture() != window) throw ScreenshotFailure.Last("selection_capture");
                        dragging = true;
                        UpdateSelection(down.X, down.Y);
                    }
                    return IntPtr.Zero;
                case NativeMethods.WM_MOUSEMOVE:
                    if (dragging)
                    {
                        if (!NativeMethods.GetCursorPos(out var move)) throw ScreenshotFailure.Last("selection_cursor");
                        UpdateSelection(move.X, move.Y);
                    }
                    return IntPtr.Zero;
                case NativeMethods.WM_LBUTTONUP:
                    if (dragging)
                    {
                        if (!NativeMethods.GetCursorPos(out var up)) throw ScreenshotFailure.Last("selection_cursor");
                        UpdateSelection(up.X, up.Y);
                        var result = selection;
                        dragging = false;
                        if (NativeMethods.GetCapture() == captureWindow) NativeMethods.ReleaseCapture();
                        Finish(result);
                    }
                    return IntPtr.Zero;
            }
        }
        catch (Exception exception)
        {
            // Ninguna excepción administrada debe atravesar el procedimiento nativo.
            if (!active && !closing) startupFailure = exception;
            if (active && !closing)
            {
                try
                {
                    report(exception is ScreenshotFailure failure
                        ? $"{failure.Stage}:{failure.Code}" : $"selection:{exception.HResult}");
                    Finish(null);
                }
                catch { /* El procedimiento nativo no puede propagar excepciones. */ }
            }
            return IntPtr.Zero;
        }
        return NativeMethods.DefWindowProc(window, message, wParam, lParam);
    }

    private void UpdateSelection(int x, int y)
    {
        selection = ScreenshotGeometry.TrySelect(start.X, start.Y, x, y, pixels.Monitors, out var rect) ? rect : null;
        foreach (var window in windows)
            if (!NativeMethods.InvalidateRect(window, IntPtr.Zero, false)) throw ScreenshotFailure.Last("selection_invalidate");
    }

    private void Paint(IntPtr window)
    {
        var dc = NativeMethods.BeginPaint(window, out var paint);
        try
        {
            if (dc == IntPtr.Zero) throw new ScreenshotFailure("selection_paint", 0);
            var index = windows.IndexOf(window);
            if (index < 0) return;
            var area = pixels.Monitors[index];
            var x = pixels.Bounds.Left - area.Left;
            var y = pixels.Bounds.Top - area.Top;
            var info = pixels.BitmapInfo;
            Draw(dc, x, y, ref info);
            var geometry = ScreenshotPaintGeometry.ForMonitor(area, selection);
            var saved = NativeMethods.SaveDC(dc);
            if (saved == 0) throw new ScreenshotFailure("selection_save_dc", 0);
            try
            {
                if (geometry is { } selected)
                {
                    var clip = selected.Exclusion;
                    if (NativeMethods.ExcludeClipRect(dc, clip.Left, clip.Top, clip.Right, clip.Bottom) == 0)
                        throw new ScreenshotFailure("selection_clip", 0);
                }
                if (geometry is not { Exclusion: var exclusion } ||
                    exclusion != new WindowRect(0, 0, area.Width, area.Height))
                    (shade ?? throw new ScreenshotFailure("selection_shade", 0)).Apply(dc, area.Width, area.Height);
            }
            finally { if (!NativeMethods.RestoreDC(dc, saved)) throw new ScreenshotFailure("selection_restore_dc", 0); }
            if (geometry is not { } frameGeometry) return;
            // El marco conserva sus bordes globales y el DC recorta lo que cae fuera del monitor.
            var rect = frameGeometry.Frame;
            var frame = new NativeMethods.Rect { Left = rect.Left, Top = rect.Top,
                Right = rect.Right, Bottom = rect.Bottom };
            if (NativeMethods.FrameRect(dc, ref frame, brush) == 0) throw new ScreenshotFailure("selection_frame", 0);
        }
        finally
        {
            if (!NativeMethods.EndPaint(window, ref paint) && dc != IntPtr.Zero)
                throw new ScreenshotFailure("selection_end_paint", 0);
        }
    }

    private void Draw(IntPtr dc, int x, int y, ref NativeMethods.ScreenshotBitmapInfo info)
    {
        using var access = pixels.Acquire();
        var result = NativeMethods.StretchDIBits(dc, x, y, pixels.Size.Width, pixels.Size.Height, 0, 0,
            pixels.Size.Width, pixels.Size.Height, access.Pointer, ref info, 0, 0x00CC0020);
        if (result == 0 || result == -1) throw ScreenshotFailure.Last("selection_draw");
        if (!NativeMethods.GdiFlush()) throw ScreenshotFailure.Last("selection_draw_flush");
    }

    private void Finish(WindowRect? result, bool restoreFocus = true)
    {
        if (closing) return;
        closing = true;
        restorePreviousFocus = restoreFocus;
        Dispose();
        completed(result);
    }

    internal static bool ShouldRestoreFocus(bool requested, IntPtr previous, IntPtr foreground, IReadOnlyCollection<IntPtr> surfaces) =>
        requested && previous != IntPtr.Zero && foreground != IntPtr.Zero &&
        previous != foreground && surfaces.Contains(foreground);

    public void Dispose()
    {
        closing = true;
        active = false;
        dragging = false;
        if (captureWindow != IntPtr.Zero && NativeMethods.GetCapture() == captureWindow) NativeMethods.ReleaseCapture();
        captureWindow = IntPtr.Zero;
        // Restaurar solo mientras una superficie propia conserva el primer plano.
        // Si el usuario cambió de aplicación, se respeta la nueva ventana.
        if (ShouldRestoreFocus(restorePreviousFocus, previousFocus, NativeMethods.GetForegroundWindow(), windows))
            NativeMethods.SetForegroundWindow(previousFocus);
        previousFocus = IntPtr.Zero;
        foreach (var window in windows) NativeMethods.DestroyWindow(window);
        windows.Clear();
        shade?.Dispose();
        shade = null;
        if (brush != IntPtr.Zero) { NativeMethods.DeleteObject(brush); brush = IntPtr.Zero; }
        if (atom != 0) { NativeMethods.UnregisterClass(className, module); atom = 0; }
    }
}
