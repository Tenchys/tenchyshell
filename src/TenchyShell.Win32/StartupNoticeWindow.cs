using System.ComponentModel;
using System.Runtime.InteropServices;

namespace TenchyShell.Win32;

/// <summary>Diálogo no modal con controles nativos para informar del arranque.</summary>
public sealed class StartupNoticeWindow : IDisposable
{
    private const uint CaptionAndSystemMenu = 0x00C80000;
    private const uint ChildVisible = 0x50000000;
    private const uint TabStop = 0x00010000;
    private const uint EditStyles = 0x00200844; // borde, desplazamiento, multilinea y solo lectura
    private const uint DefaultButton = 1;
    private const uint Command = 0x0111;
    private const uint NonClientDestroy = 0x0082;
    private const uint SetFont = 0x0030;
    private readonly MessageLoopHost loop;
    private readonly NativeMethods.WindowProc procedure;
    private readonly string className = "TenchyShell.StartupNotice." + Guid.NewGuid().ToString("N");
    private readonly IntPtr module;
    private IntPtr window;
    private IntPtr edit;
    private IntPtr button;
    private ushort atom;

    public StartupNoticeWindow(MessageLoopHost loop)
    {
        this.loop = loop;
        procedure = WindowProcedure;
        module = NativeMethods.GetModuleHandle(null);
    }

    public static void ShowError(string title, string text) => NativeMethods.MessageBox(IntPtr.Zero, text, title, 0x10);

    public void Show(string text)
    {
        if (!loop.IsOnMessageLoopThread) throw new InvalidOperationException("El aviso debe mostrarse en el message loop.");
        if (window != IntPtr.Zero) throw new InvalidOperationException("El aviso ya está visible.");
        try
        {
            var definition = new NativeMethods.WindowClass
            {
                Size = (uint)Marshal.SizeOf<NativeMethods.WindowClass>(),
                WindowProcedure = procedure, Instance = module, ClassName = className,
                Background = new IntPtr(NativeMethods.COLOR_WINDOW + 1)
            };
            atom = NativeMethods.RegisterClassEx(ref definition);
            if (atom == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
            var monitor = NativeMethods.MonitorFromWindow(IntPtr.Zero, NativeMethods.MONITOR_DEFAULTTOPRIMARY);
            var info = new NativeMethods.MonitorInfo { Size = (uint)Marshal.SizeOf<NativeMethods.MonitorInfo>() };
            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "No se pudo obtener el área del monitor.");
            var scale = NativeMethods.GetDpiForSystem() / 96.0;
            int Px(int value) => (int)Math.Round(value * scale);
            var width = Math.Min(Px(580), info.Work.Right - info.Work.Left);
            var height = Math.Min(Px(370), info.Work.Bottom - info.Work.Top);
            var x = info.Work.Left + (info.Work.Right - info.Work.Left - width) / 2;
            var y = info.Work.Top + (info.Work.Bottom - info.Work.Top - height) / 2;
            window = NativeMethods.CreateWindowEx(0, className, "TenchyShell — Atajos no disponibles",
                CaptionAndSystemMenu, x, y, width, height, IntPtr.Zero, IntPtr.Zero, module, IntPtr.Zero);
            if (window == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            if (!NativeMethods.GetClientRect(window, out var client)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var layout = NoticeLayout.Calculate(client.Right, client.Bottom, NativeMethods.GetDpiForWindow(window));
            edit = CreateControl("EDIT", text, ChildVisible | TabStop | EditStyles,
                layout.EditX, layout.EditY, layout.EditWidth, layout.EditHeight, IntPtr.Zero);
            button = CreateControl("BUTTON", "Cerrar", ChildVisible | TabStop | DefaultButton,
                layout.ButtonX, layout.ButtonY, layout.ButtonWidth, layout.ButtonHeight, new IntPtr(1));
            var font = NativeMethods.GetStockObject(17); // DEFAULT_GUI_FONT
            NativeMethods.SendMessage(edit, SetFont, font, new IntPtr(1));
            NativeMethods.SendMessage(button, SetFont, font, new IntPtr(1));
            loop.SetModelessDialog(window);
            NativeMethods.ShowWindow(window, NativeMethods.SW_SHOW);
            NativeMethods.SetFocus(button);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private IntPtr CreateControl(string type, string text, uint style, int x, int y, int width, int height, IntPtr id)
    {
        var control = NativeMethods.CreateWindowEx(0, type, text, style, x, y, width, height, window, id, module, IntPtr.Zero);
        if (control == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        return control;
    }

    private IntPtr WindowProcedure(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam)
    {
        if (message == NativeMethods.WM_DPICHANGED && lParam != IntPtr.Zero)
        {
            var suggested = Marshal.PtrToStructure<NativeMethods.Rect>(lParam);
            NativeMethods.SetWindowPos(hwnd, IntPtr.Zero, suggested.Left, suggested.Top,
                suggested.Right - suggested.Left, suggested.Bottom - suggested.Top,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);
            if (edit != IntPtr.Zero && button != IntPtr.Zero && NativeMethods.GetClientRect(hwnd, out var client))
            {
                var layout = NoticeLayout.Calculate(client.Right, client.Bottom, (uint)(wParam.ToInt64() & 0xffff));
                Position(edit, layout.EditX, layout.EditY, layout.EditWidth, layout.EditHeight);
                Position(button, layout.ButtonX, layout.ButtonY, layout.ButtonWidth, layout.ButtonHeight);
            }
            return IntPtr.Zero;
        }
        if (message == Command && (wParam.ToInt64() & 0xffff) is 1 or 2)
        {
            NativeMethods.DestroyWindow(hwnd);
            return IntPtr.Zero;
        }
        if (message == NonClientDestroy)
        {
            window = IntPtr.Zero;
            edit = button = IntPtr.Zero;
            loop.SetModelessDialog(IntPtr.Zero);
        }
        return NativeMethods.DefWindowProc(hwnd, message, wParam, lParam);
    }

    private static void Position(IntPtr control, int x, int y, int width, int height) =>
        NativeMethods.SetWindowPos(control, IntPtr.Zero, x, y, width, height,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE);

    public void Dispose()
    {
        if (window != IntPtr.Zero) NativeMethods.DestroyWindow(window);
        if (atom != 0)
        {
            NativeMethods.UnregisterClass(className, module);
            atom = 0;
        }
    }

    /// <summary>Aviso nativo para un fallo fatal antes de iniciar la sesión.</summary>
    public static void ShowFatalRecoveryError(string hotkey) =>
        NativeMethods.MessageBox(IntPtr.Zero,
            $"No se pudo registrar el atajo obligatorio de recuperación ({hotkey}).\n\nTenchyShell no iniciará la sesión. Comprueba si otra aplicación utiliza ese atajo y vuelve a intentarlo.",
            "TenchyShell — Recuperación no disponible", 0x00000010 | 0x00010000);
}

internal readonly record struct NoticeLayout(int EditX, int EditY, int EditWidth, int EditHeight,
    int ButtonX, int ButtonY, int ButtonWidth, int ButtonHeight)
{
    public static NoticeLayout Calculate(int width, int height, uint dpi)
    {
        int Px(int value) => (int)Math.Round(value * Math.Max(96u, dpi) / 96.0);
        var margin = Math.Min(Px(16), Math.Max(0, Math.Min(width / 8, height / 12)));
        var buttonWidth = Math.Min(Px(100), Math.Max(1, width - 2 * margin));
        var buttonHeight = Math.Min(Px(30), Math.Max(1, height / 3));
        return new(margin, margin, Math.Max(1, width - 2 * margin),
            Math.Max(1, height - 3 * margin - buttonHeight),
            Math.Max(0, width - margin - buttonWidth), Math.Max(0, height - margin - buttonHeight),
            buttonWidth, buttonHeight);
    }
}

internal static partial class NativeMethods
{
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsChild(IntPtr parent, IntPtr child);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsDialogMessage(IntPtr dialog, ref Message message);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetClientRect(IntPtr window, out Rect rect);

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForSystem();

    [DllImport("user32.dll")]
    internal static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "SendMessageW")]
    internal static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);
}
