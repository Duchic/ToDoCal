using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace ToDoCal;

internal sealed class GlobalTaskShortcut : IDisposable
{
    private const int MessageHotkey = 0x0312;
    private const int Identifier = 1;
    private const uint Alt = 0x0001, Control = 0x0002, NoRepeat = 0x4000;
    private const uint KeyT = 0x54;
    public const string DisplayName = "Ctrl+Alt+T";

    private readonly Window window;
    private readonly Action open;
    private HwndSource? source;
    public bool Registered => source is not null;

    public GlobalTaskShortcut(Window window, Action open)
    {
        this.window = window;
        this.open = open;
        window.SourceInitialized += Register;
    }

    private void Register(object? sender, EventArgs e)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource handle ||
            !RegisterHotKey(handle.Handle, Identifier, Alt | Control | NoRepeat, KeyT)) return;
        source = handle;
        source.AddHook(Receive);
    }

    private IntPtr Receive(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == MessageHotkey && wParam.ToInt32() == Identifier)
        {
            handled = true;
            window.Dispatcher.BeginInvoke(open);
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        window.SourceInitialized -= Register;
        if (source is { IsDisposed: false } handle)
        {
            UnregisterHotKey(handle.Handle, Identifier);
            handle.RemoveHook(Receive);
        }
        source = null;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}
