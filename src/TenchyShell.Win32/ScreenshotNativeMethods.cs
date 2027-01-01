using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;

namespace TenchyShell.Win32;

internal static partial class NativeMethods
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct ScreenshotBitmapInfo
    {
        internal uint Size;
        internal int Width, Height;
        internal ushort Planes, BitCount;
        internal uint Compression, ImageSize;
        internal int XPelsPerMeter, YPelsPerMeter;
        internal uint ColorsUsed, ColorsImportant;
    }

    // BLENDFUNCTION se pasa por valor como cuatro bytes, también en x64.
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct ScreenshotBlendFunction
    {
        internal byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
    }

    [DllImport("msimg32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AlphaBlend(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, int sourceWidth, int sourceHeight,
        ScreenshotBlendFunction blend);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern IntPtr CreateDIBSection(IntPtr dc, ref ScreenshotBitmapInfo info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll", EntryPoint = "CreateDIBSection", SetLastError = true)]
    internal static extern ScreenshotDibHandle CreateOwnedScreenshotDib(IntPtr dc, ref ScreenshotBitmapInfo info, uint usage,
        out IntPtr bits, IntPtr section, uint offset);

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern bool GdiFlush();

    [DllImport("gdi32.dll", SetLastError = true)]
    internal static extern int StretchDIBits(IntPtr dc, int x, int y, int width, int height,
        int sourceX, int sourceY, int sourceWidth, int sourceHeight, IntPtr bits,
        ref ScreenshotBitmapInfo info, uint usage, uint rasterOperation);

    [DllImport("gdi32.dll")] internal static extern int SaveDC(IntPtr dc);
    [DllImport("gdi32.dll")] internal static extern bool RestoreDC(IntPtr dc, int saved);
    [DllImport("gdi32.dll")] internal static extern int ExcludeClipRect(IntPtr dc, int left, int top, int right, int bottom);
    [DllImport("user32.dll")] internal static extern int FrameRect(IntPtr dc, ref Rect rect, IntPtr brush);
    [DllImport("user32.dll")] internal static extern IntPtr SetCapture(IntPtr window);
    [DllImport("user32.dll")] internal static extern bool ReleaseCapture();
    [DllImport("user32.dll")] internal static extern IntPtr GetCapture();
    [DllImport("user32.dll")] internal static extern IntPtr GetFocus();
    [DllImport("user32.dll")] internal static extern IntPtr GetThreadDpiAwarenessContext();
    [DllImport("user32.dll")] internal static extern bool AreDpiAwarenessContextsEqual(IntPtr first, IntPtr second);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetClipboardData(uint format, IntPtr data);
    [DllImport("user32.dll")] internal static extern bool CloseClipboard();
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr GlobalLock(IntPtr memory);
    [DllImport("kernel32.dll")] internal static extern bool GlobalUnlock(IntPtr memory);
    [DllImport("kernel32.dll")] internal static extern IntPtr GlobalFree(IntPtr memory);
    [DllImport("gdiplus.dll")] internal static extern int GdipCreateBitmapFromScan0(
        int width, int height, int stride, int format, IntPtr scan0, out IntPtr bitmap);
    [DllImport("gdiplus.dll")] internal static extern int GdipSaveImageToStream(
        IntPtr image, [MarshalAs(UnmanagedType.Interface)] IStream stream, ref Guid encoder, IntPtr parameters);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageWidth(IntPtr image, out uint width);
    [DllImport("gdiplus.dll")] internal static extern int GdipGetImageHeight(IntPtr image, out uint height);
    [DllImport("gdiplus.dll")] internal static extern int GdipBitmapGetPixel(IntPtr bitmap, int x, int y, out uint color);
    [DllImport("ole32.dll")] internal static extern int CreateStreamOnHGlobal(
        IntPtr memory, [MarshalAs(UnmanagedType.Bool)] bool deleteOnRelease, out IStream stream);
}
