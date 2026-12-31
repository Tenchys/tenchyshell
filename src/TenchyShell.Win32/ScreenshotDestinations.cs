using System.Runtime.InteropServices;
using TenchyShell.Core.Configuration;

namespace TenchyShell.Win32;

internal interface IScreenshotClipboardNative
{
    IntPtr Allocate(nuint bytes);
    IntPtr Lock(IntPtr memory);
    void Write(IntPtr pointer, ScreenshotPixels pixels);
    void Unlock(IntPtr memory);
    bool Open(IntPtr owner);
    bool Empty();
    bool Set(IntPtr memory);
    void Close();
    void Free(IntPtr memory);
    int LastError { get; }
}

internal sealed class ScreenshotClipboardNative : IScreenshotClipboardNative
{
    public IntPtr Allocate(nuint bytes) => NativeMethods.GlobalAlloc(0x0002, bytes);
    public IntPtr Lock(IntPtr memory) => NativeMethods.GlobalLock(memory);
    public void Write(IntPtr pointer, ScreenshotPixels pixels)
    {
        Marshal.StructureToPtr(pixels.BitmapInfo, pointer, false);
        pixels.CopyTo(IntPtr.Add(pointer, Marshal.SizeOf<NativeMethods.ScreenshotBitmapInfo>()));
    }
    public void Unlock(IntPtr memory) => NativeMethods.GlobalUnlock(memory);
    public bool Open(IntPtr owner) => NativeMethods.OpenClipboard(owner);
    public bool Empty() => NativeMethods.EmptyClipboard();
    public bool Set(IntPtr memory) => NativeMethods.SetClipboardData(8, memory) != IntPtr.Zero;
    public void Close() => NativeMethods.CloseClipboard();
    public void Free(IntPtr memory) => NativeMethods.GlobalFree(memory);
    public int LastError => Marshal.GetLastWin32Error();
}

internal static class ScreenshotDestinations
{
    private static readonly Guid PngEncoder = new("557CF406-1A04-11D3-9A73-0000F81EF32E");

    internal static string CopyToClipboard(IntPtr owner, ScreenshotPixels pixels, IScreenshotClipboardNative? native = null)
    {
        native ??= new ScreenshotClipboardNative();
        var headerSize = Marshal.SizeOf<NativeMethods.ScreenshotBitmapInfo>();
        var memory = native.Allocate(checked((nuint)(headerSize + pixels.Size.Bytes)));
        if (memory == IntPtr.Zero) return $"clipboard_allocate:{native.LastError}";
        var opened = false;
        try
        {
            var pointer = native.Lock(memory);
            if (pointer == IntPtr.Zero) return $"clipboard_lock:{native.LastError}";
            try
            {
                native.Write(pointer, pixels);
            }
            finally { native.Unlock(memory); }
            if (owner == IntPtr.Zero || !native.Open(owner))
                return $"clipboard_open:{native.LastError}";
            opened = true;
            if (!native.Empty()) return $"clipboard_empty:{native.LastError}";
            if (!native.Set(memory)) return $"clipboard_set_may_be_empty:{native.LastError}";
            memory = IntPtr.Zero;
            return "clipboard_ok";
        }
        finally
        {
            if (opened) native.Close();
            if (memory != IntPtr.Zero) native.Free(memory);
        }
    }

    internal static void SavePng(ref ScreenshotPixels? pending, string directory, CancellationToken cancellation)
    {
        System.Runtime.InteropServices.ComTypes.IStream? stream = null;
        string? temporary = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!ScreenshotDirectory.IsLocalVolume(directory)) throw new ScreenshotFailure("png_local_volume", 0);
            // El DIB se libera antes de que el escritor toque el disco.
            stream = EncodeAndRelease(ref pending);

            cancellation.ThrowIfCancellationRequested();
            Directory.CreateDirectory(directory);
            var id = Guid.NewGuid().ToString("N");
            var timestamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
            var destination = Path.Combine(directory, $"Screenshot-{timestamp}-{id}.png");
            var candidate = Path.Combine(directory, $".TenchyShell-{id}.tmp");
            using (var output = new FileStream(candidate, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                temporary = candidate;
                stream.Seek(0, 0, IntPtr.Zero);
                var buffer = new byte[65536];
                var countPointer = Marshal.AllocCoTaskMem(sizeof(int));
                try
                {
                    while (true)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        stream.Read(buffer, buffer.Length, countPointer);
                        var count = Marshal.ReadInt32(countPointer);
                        if (count == 0) break;
                        output.Write(buffer, 0, count);
                    }
                }
                finally { Marshal.FreeCoTaskMem(countPointer); }
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, destination, false);
            temporary = null;
        }
        finally
        {
            // También se descarta la referencia si falla la validación o se cancela antes de codificar.
            pending?.Dispose();
            pending = null;
            if (temporary is not null)
            {
                try { File.Delete(temporary); }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
            }
            if (stream is not null) Marshal.ReleaseComObject(stream);
        }
    }

    internal static System.Runtime.InteropServices.ComTypes.IStream EncodeAndRelease(ref ScreenshotPixels? pending) =>
        EncodeAndRelease(ref pending, PngEncoder);

    internal static System.Runtime.InteropServices.ComTypes.IStream EncodeAndRelease(ref ScreenshotPixels? pending, Guid encoder)
    {
        try { return Encode(ref pending, encoder); }
        finally
        {
            pending?.Dispose();
            pending = null;
        }
    }

    private static System.Runtime.InteropServices.ComTypes.IStream Encode(ref ScreenshotPixels? pending, Guid encoder)
    {
        var pixels = pending ?? throw new ArgumentNullException(nameof(pending));
        using var access = pixels.Acquire();
        var input = new NativeMethods.GdiplusStartupInput { Version = 1 };
        var status = NativeMethods.GdiplusStartup(out var token, ref input, out _);
        if (status != 0) throw new ScreenshotFailure("gdiplus_start", status);
        IntPtr image = IntPtr.Zero;
        System.Runtime.InteropServices.ComTypes.IStream? stream = null;
        var encoded = false;
        try
        {
            status = NativeMethods.GdipCreateBitmapFromScan0(pixels.Size.Width, pixels.Size.Height,
                pixels.Size.Stride, 0x26200A, access.Pointer, out image);
            if (status != 0) throw new ScreenshotFailure("png_bitmap", status);
            var hr = NativeMethods.CreateStreamOnHGlobal(IntPtr.Zero, true, out stream);
            if (hr < 0) throw new ScreenshotFailure("png_stream", hr);
            status = NativeMethods.GdipSaveImageToStream(image, stream, ref encoder, IntPtr.Zero);
            if (status != 0) throw new ScreenshotFailure("png_encode", status);
            encoded = true;
            return stream;
        }
        finally
        {
            if (image != IntPtr.Zero) NativeMethods.GdipDisposeImage(image);
            NativeMethods.GdiplusShutdown(token);
            if (!encoded && stream is not null) Marshal.ReleaseComObject(stream);
        }
    }
}
