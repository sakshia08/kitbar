// SPDX-License-Identifier: GPL-3.0-or-later
using System.Diagnostics;
using System.Windows;
using Kitbar.App.Hosting;
using Kitbar.App.Interop;
using Kitbar.App.UI;
using Microsoft.Win32;

namespace Kitbar.App.Features.Tools;

public sealed class QuickTogglesSettings { }

public sealed class QuickTogglesModule(FeatureContext ctx) : FeatureModule<QuickTogglesSettings>(ctx, "quickToggles")
{
    private const string PersonalizeKey = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    protected override void OnStart() { }

    public override FrameworkElement CreateTile() => Ui.Wrap(
        Ui.Button("Dark / light", () => Run(ToggleDarkMode)),
        Ui.Button("Desktop icons", () => Run(ToggleDesktopIcons)),
        Ui.Button("Empty Recycle Bin", () => Run(EmptyRecycleBin)),
        Ui.Button("Screen off", () => Native.PostMessageW(Native.HWND_BROADCAST, Native.WM_SYSCOMMAND, new IntPtr(Native.SC_MONITORPOWER), new IntPtr(2))),
        Ui.Button("Lock", () => Native.LockWorkStation()),
        Ui.Button("Sleep", () => System.Windows.Forms.Application.SetSuspendState(System.Windows.Forms.PowerState.Suspend, false, false)),
        Ui.Button("Restart Explorer", () => Run(() => _ = RestartExplorerAsync())));

    private static void ToggleDarkMode()
    {
        using var key = Registry.CurrentUser.CreateSubKey(PersonalizeKey);
        bool light = key.GetValue("AppsUseLightTheme") is int v && v == 1;
        int next = light ? 0 : 1;
        key.SetValue("AppsUseLightTheme", next, RegistryValueKind.DWord);
        key.SetValue("SystemUsesLightTheme", next, RegistryValueKind.DWord);
        Native.SendMessageTimeout(Native.HWND_BROADCAST, Native.WM_SETTINGCHANGE, IntPtr.Zero, "ImmersiveColorSet", 0x2 /* abort if hung */, 1000, out _);
        Osd.Show(light ? "🌙 Dark mode" : "☀ Light mode");
    }

    private static void ToggleDesktopIcons()
    {
        var view = FindDesktopView();
        if (view == IntPtr.Zero) { Osd.Show("Couldn't find the desktop"); return; }
        Native.SendMessageW(view, Native.WM_COMMAND, new IntPtr(0x7402), IntPtr.Zero); // "Show desktop icons" menu command
    }

    private static IntPtr FindDesktopView()
    {
        var progman = Native.FindWindowW("Progman", null);
        var view = Native.FindWindowExW(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (view != IntPtr.Zero) return view;
        IntPtr found = IntPtr.Zero;
        Native.EnumWindows((hwnd, _) =>
        {
            var v = Native.FindWindowExW(hwnd, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (v != IntPtr.Zero) { found = v; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    private static void EmptyRecycleBin()
    {
        var info = new Native.SHQUERYRBINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<Native.SHQUERYRBINFO>() };
        Native.SHQueryRecycleBin(null, ref info);
        if (info.i64NumItems == 0) { Osd.Show("Recycle Bin is already empty"); return; }
        var answer = MessageBox.Show(
            $"Permanently delete {info.i64NumItems} item(s) ({info.i64Size / 1024.0 / 1024.0:0.#} MB) from the Recycle Bin?",
            AppInfo.Name, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.OK) return;
        Native.SHEmptyRecycleBinW(IntPtr.Zero, null, Native.SHERB_NOCONFIRMATION | Native.SHERB_NOPROGRESSUI);
        Osd.Show("Recycle Bin emptied");
    }

    private static async Task RestartExplorerAsync()
    {
        foreach (var p in Process.GetProcessesByName("explorer"))
        {
            using (p) { try { p.Kill(); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        }
        await Task.Delay(2000); // Windows usually restarts the shell itself
        if (Process.GetProcessesByName("explorer").Length == 0) Process.Start("explorer.exe");
    }
}
