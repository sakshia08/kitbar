// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using System.Windows;
using Kitbar.App.Interop;

namespace Kitbar.App.Services;

/// <summary>Raises <see cref="Changed"/> when another app changes the clipboard.</summary>
public sealed class ClipboardMonitor : IDisposable
{
    private readonly MessageWindow _window;
    private readonly uint _excludeFormat = Native.RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing");
    private readonly uint _historyFormat = Native.RegisterClipboardFormatW("CanIncludeInClipboardHistory");
    private readonly uint _viewerIgnore = Native.RegisterClipboardFormatW("Clipboard Viewer Ignore");
    private bool _listening;

    /// <summary>Raised on the UI thread for clipboard changes made by other apps (never for our own writes).</summary>
    public event Action? Changed;

    public ClipboardMonitor(MessageWindow window)
    {
        _window = window;
        _window.Message += OnMessage;
        _listening = Native.AddClipboardFormatListener(_window.Handle);
        if (!_listening) Log.Error("AddClipboardFormatListener failed: " + Marshal.GetLastWin32Error());
    }

    private void OnMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg != Native.WM_CLIPBOARDUPDATE || IsOwnChange()) return;
        Changed?.Invoke();
    }

    private static bool IsOwnChange()
    {
        var owner = Native.GetClipboardOwner();
        if (owner == IntPtr.Zero) return false;
        Native.GetWindowThreadProcessId(owner, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>True when the copying app (e.g. a password manager) asked clipboard tools not to record it.</summary>
    public bool IsSensitive()
    {
        if (Native.IsClipboardFormatAvailable(_excludeFormat) || Native.IsClipboardFormatAvailable(_viewerIgnore)) return true;
        if (!Native.IsClipboardFormatAvailable(_historyFormat)) return false;
        try
        {
            if (Clipboard.GetData("CanIncludeInClipboardHistory") is MemoryStream ms && ms.Length >= 4)
            {
                var bytes = ms.ToArray();
                return BitConverter.ToInt32(bytes, 0) == 0;
            }
        }
        catch (COMException) { }
        return false;
    }

    /// <summary>Clipboard access fails if another app holds it open; retry briefly.</summary>
    public static T? Retry<T>(Func<T> read, int attempts = 5)
    {
        for (int i = 0; i < attempts; i++)
        {
            try { return read(); }
            catch (COMException) { Thread.Sleep(30); }
            catch (ExternalException) { Thread.Sleep(30); }
        }
        return default;
    }

    public static bool Retry(Action write, int attempts = 5) =>
        Retry(() => { write(); return true; }, attempts);

    public void Dispose()
    {
        _window.Message -= OnMessage;
        if (_listening) Native.RemoveClipboardFormatListener(_window.Handle);
    }
}
