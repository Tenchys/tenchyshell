using System.Runtime.InteropServices;
using TenchyShell.Core.Screenshots;
using TenchyShell.Core.Windows;
using Xunit;

namespace TenchyShell.Win32.Tests;

public class ScreenshotDestinationTests
{
    private static ScreenshotPixels CreatePixels(WindowRect bounds, WindowRect[] monitors, ScreenshotSize size, byte[] bytes)
    {
        var pixels = ScreenshotPixels.Create(bounds, monitors, size);
        try
        {
            using var access = pixels.Acquire();
            bytes.AsSpan().CopyTo(access.Bytes);
            return pixels;
        }
        catch
        {
            pixels.Dispose();
            throw;
        }
    }

    [Fact]
    public void ControllerCanBeCreatedWithoutAccessingTheConfiguredVolume()
    {
        using var controller = new ScreenshotController("Z:/TenchyShell/Unavailable", _ => { });
    }

    [Theory]
    [InlineData("allocate", "clipboard_allocate:5", false, false)]
    [InlineData("lock", "clipboard_lock:5", true, false)]
    [InlineData("open", "clipboard_open:5", true, false)]
    [InlineData("empty", "clipboard_empty:5", true, true)]
    [InlineData("set", "clipboard_set_may_be_empty:5", true, true)]
    [InlineData("", "clipboard_ok", false, true)]
    public void ClipboardTransfersOwnershipOnlyOnSuccess(string failure, string result, bool freed, bool closed)
    {
        var native = new FakeClipboard(failure);
        using var pixels = CreatePixels(new(0, 0, 1, 1), [new(0, 0, 1, 1)], new(1, 1, 4, 4), [0, 0, 0, 255]);
        Assert.Equal(result, ScreenshotDestinations.CopyToClipboard(new IntPtr(1), pixels, native));
        Assert.Equal(freed, native.Calls.Contains("free"));
        Assert.Equal(closed, native.Calls.Contains("close"));
        if (native.Calls.Contains("open"))
            Assert.True(native.Calls.IndexOf("write") < native.Calls.IndexOf("open"));
        if (failure == "open") Assert.DoesNotContain("empty", native.Calls);
        if (failure == "") Assert.DoesNotContain("free", native.Calls);
    }

    private sealed class FakeClipboard(string failure) : IScreenshotClipboardNative
    {
        internal List<string> Calls { get; } = new();
        private bool Step(string name) { Calls.Add(name); return failure != name; }
        public IntPtr Allocate(nuint bytes) => Step("allocate") ? new IntPtr(1) : IntPtr.Zero;
        public IntPtr Lock(IntPtr memory) => Step("lock") ? new IntPtr(2) : IntPtr.Zero;
        public void Write(IntPtr pointer, ScreenshotPixels pixels) => Step("write");
        public void Unlock(IntPtr memory) => Step("unlock");
        public bool Open(IntPtr owner) => Step("open");
        public bool Empty() => Step("empty");
        public bool Set(IntPtr memory) => Step("set");
        public void Close() => Step("close");
        public void Free(IntPtr memory) => Step("free");
        public int LastError => 5;
    }

    [Fact]
    public void CropCopiesOriginalRowsWithoutDecorations()
    {
        using var pixels = CreatePixels(new(-2, -1, 1, 1), [new(-2, -1, 1, 1)],
            new(3, 2, 12, 24), Enumerable.Range(0, 24).Select(i => (byte)i).ToArray());
        using var crop = pixels.Crop(new(-1, -1, 1, 1));
        Assert.Equal(new ScreenshotSize(2, 2, 8, 16), crop.Size);
        using var access = crop.Acquire();
        Assert.Equal(new byte[] { 4, 5, 6, 7, 8, 9, 10, 11, 16, 17, 18, 19, 20, 21, 22, 23 }, access.Bytes.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => pixels.Crop(new(-3, -1, 1, 1)));
    }

    [Fact]
    public void PngWritesCompleteUniqueFilesAndCancelsWithoutArtifacts()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-png-" + Guid.NewGuid().ToString("N"));
        static ScreenshotPixels Create() => CreatePixels(new(0, 0, 2, 1), [new(0, 0, 2, 1)],
            new(2, 1, 8, 8), [0, 0, 255, 255, 0, 255, 0, 255]);
        try
        {
            ScreenshotPixels? pending = Create();
            Assert.Throws<OperationCanceledException>(() => ScreenshotDestinations.SavePng(ref pending, directory, new CancellationToken(true)));
            Assert.Null(pending);
            Assert.False(Directory.Exists(directory));
            pending = Create();
            ScreenshotDestinations.SavePng(ref pending, directory, CancellationToken.None);
            Assert.Null(pending);
            pending = Create();
            ScreenshotDestinations.SavePng(ref pending, directory, CancellationToken.None);
            Assert.Null(pending);
            var files = Directory.GetFiles(directory);
            Assert.Equal(2, files.Length);
            foreach (var file in files)
            {
                Assert.EndsWith(".png", file);
                Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, File.ReadAllBytes(file)[..8]);
                var input = new NativeMethods.GdiplusStartupInput { Version = 1 };
                Assert.Equal(0, NativeMethods.GdiplusStartup(out var token, ref input, out _));
                IntPtr image = IntPtr.Zero;
                try
                {
                    Assert.Equal(0, NativeMethods.GdipLoadImageFromFile(file, out image));
                    Assert.Equal(0, NativeMethods.GdipGetImageWidth(image, out var width));
                    Assert.Equal(0, NativeMethods.GdipGetImageHeight(image, out var height));
                    Assert.Equal(2u, width);
                    Assert.Equal(1u, height);
                    Assert.Equal(0, NativeMethods.GdipBitmapGetPixel(image, 0, 0, out var red));
                    Assert.Equal(0xFFFF0000u, red);
                    Assert.Equal(0, NativeMethods.GdipBitmapGetPixel(image, 1, 0, out var green));
                    Assert.Equal(0xFF00FF00u, green);
                }
                finally
                {
                    if (image != IntPtr.Zero) NativeMethods.GdipDisposeImage(image);
                    NativeMethods.GdiplusShutdown(token);
                }
            }
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }

    [Fact]
    public void EncodedStreamIsAvailableAfterPixelsAreReleased()
    {
        ScreenshotPixels? pending = CreatePixels(new(0, 0, 1, 1), [new(0, 0, 1, 1)], new(1, 1, 4, 4), [0, 0, 255, 255]);
        var stream = ScreenshotDestinations.EncodeAndRelease(ref pending);
        try
        {
            Assert.Null(pending);
            stream.Seek(0, 0, IntPtr.Zero);
            var signature = new byte[8];
            stream.Read(signature, signature.Length, IntPtr.Zero);
            Assert.Equal(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, signature);
        }
        finally { Marshal.ReleaseComObject(stream); }
    }

    [Fact]
    public void EncodingFailureReleasesPendingPixels()
    {
        // Un identificador desconocido hace fallar al codificador GDI+ sin acceder al disco.
        var pixels = CreatePixels(new(0, 0, 1, 1), [new(0, 0, 1, 1)], new(1, 1, 4, 4), [0, 0, 0, 255]);
        ScreenshotPixels? pending = pixels;
        var failure = Assert.Throws<ScreenshotFailure>(() => ScreenshotDestinations.EncodeAndRelease(ref pending, Guid.Empty));
        Assert.Equal("png_encode", failure.Stage);
        Assert.Null(pending);
        Assert.Throws<ObjectDisposedException>(() => { using var access = pixels.Acquire(); });
    }

    [Fact]
    public void DiskFailureDoesNotPublishPartialFiles()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TenchyShell-png-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var existing = Path.Combine(directory, "not-a-directory");
            File.WriteAllText(existing, "preserve");
            var pixels = CreatePixels(new(0, 0, 1, 1), [new(0, 0, 1, 1)], new(1, 1, 4, 4), [0, 0, 0, 255]);
            ScreenshotPixels? pending = pixels;
            Assert.ThrowsAny<IOException>(() => ScreenshotDestinations.SavePng(ref pending, existing, CancellationToken.None));
            Assert.Null(pending);
            Assert.Equal("preserve", File.ReadAllText(existing));
            Assert.Single(Directory.GetFiles(directory));
        }
        finally { Directory.Delete(directory, true); }
    }
}
